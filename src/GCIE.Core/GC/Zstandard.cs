using System;
using System.IO;
using GCIE;

namespace GC
{
    /// <summary>
    /// Decompresses Zstandard data, which RVZ images use. .NET Framework and .NET 10 can't do that on their own.
    /// Format: https://github.com/facebook/zstd/blob/dev/doc/zstd_compression_format.md (also RFC 8878). The names in the
    /// comments are those of this document.
    ///
    /// How it works: The data consists of blocks of at most 128 KiB. A compressed block has two parts:
    ///  1. Literals: all bytes that are new, in one piece. They are compressed with Huffman codes (short codes for common bytes).
    ///  2. Sequences: a list of "copy this many literals, then repeat this many bytes from further back". Their numbers are
    ///     compressed with FSE, which is similar to Huffman, but can use fractions of a bit for a common value.
    /// Both kinds of codes are written backwards, so they are read from the end of their data to its start.
    ///
    /// Not supported: dictionaries (RVZ doesn't use them). A checksum at the end of the data is not checked.
    /// An object can be used for any number of files, one after another. That saves creating the tables again.
    /// </summary>
    public sealed class ZstandardDecoder
    {
        private const uint Magic = 0xFD2FB528;
        private const int MaxBlockSize = 128 * 1024;
        // The bits are read 8 bytes at once, so there has to be something after the end of the data
        private const int Padding = 16;

        private readonly byte[] block = new byte[MaxBlockSize + Padding];

        // The tables stay valid for the next blocks, which can use them again
        private readonly HuffmanTable huffman = new HuffmanTable();
        private readonly FSETable weightTable = new FSETable(6);
        private readonly SequenceTable literalLengths = new SequenceTable(9, LiteralLengthBase, LiteralLengthBits, DefaultLiteralLengths);
        private readonly SequenceTable offsets = new SequenceTable(8, null, null, DefaultOffsets);
        private readonly SequenceTable matchLengths = new SequenceTable(9, MatchLengthBase, MatchLengthBits, DefaultMatchLengths);

        // The literals of the current block: in their own buffer, or directly in the block if they are not compressed
        private readonly byte[] literalBuffer = new byte[MaxBlockSize];
        private byte[] literals;
        private int literalPosition, literalEnd;

        // The three last distances. The sequences can refer to them with a very small number.
        private uint repeat1, repeat2, repeat3;

        private byte[] output;
        private int written, outputEnd;

        /// <summary>
        /// Decompresses one frame. Returns the size of the decompressed data. It must fit into the first maxSize bytes of target.
        /// </summary>
        public int Decompress(byte[] data, int size, byte[] target, int maxSize)
        {
            if (data == null || target == null)
            {
                throw new ArgumentNullException(data == null ? nameof(data) : nameof(target));
            }
            if (size < 0 || size > data.Length || maxSize < 0 || maxSize > target.Length)
            {
                throw new ArgumentOutOfRangeException(size < 0 || size > data.Length ? nameof(size) : nameof(maxSize));
            }
            output = target;
            outputEnd = maxSize;
            written = 0;
            try
            {
                int position = ReadFrameHeader(data, size, out long contentSize);
                huffman.Reset();
                literalLengths.Reset();
                offsets.Reset();
                matchLengths.Reset();
                repeat1 = 1;
                repeat2 = 4;
                repeat3 = 8;

                bool last;
                do
                {
                    // Block_Header: 1 bit for the last block, 2 bits for the type, 21 bits for the size
                    Check(size - position >= 3, "it ends too early");
                    int header = data[position] | data[position + 1] << 8 | data[position + 2] << 16;
                    position += 3;
                    last = (header & 1) != 0;
                    int blockSize = header >> 3;
                    int stored = (header >> 1 & 3) == 1 ? 1 : blockSize;
                    Check(blockSize <= MaxBlockSize, "a block is too big");
                    Check(stored <= size - position, "it ends too early");
                    switch (header >> 1 & 3)
                    {
                        case 0: // Raw_Block: not compressed
                            CheckSpace(blockSize);
                            Buffer.BlockCopy(data, position, output, written, blockSize);
                            written += blockSize;
                            break;
                        case 1: // RLE_Block: one byte, repeated
                            CheckSpace(blockSize);
                            Fill(output, written, blockSize, data[position]);
                            written += blockSize;
                            break;
                        case 2: // Compressed_Block
                            Buffer.BlockCopy(data, position, block, 0, blockSize);
                            ReadSequences(ReadLiterals(blockSize), blockSize);
                            break;
                        default:
                            throw Damaged("a block has an unknown type");
                    }
                    position += stored;
                }
                while (!last);
                Check(contentSize < 0 || contentSize == written, "it has the wrong size");
                return written;
            }
            finally
            {
                output = null; // don't keep the buffer of the caller
            }
        }

        private static int ReadFrameHeader(byte[] data, int size, out long contentSize)
        {
            Check(size >= 6 && LittleEndian.ReadUInt32(data, 0) == Magic, "the magic number is missing");
            int descriptor = data[4];
            Check((descriptor & 0x08) == 0, "it uses an unknown feature");
            bool isSingleSegment = (descriptor & 0x20) != 0;
            int contentSizeFlag = descriptor >> 6;
            // The Window_Descriptor only says how much memory is needed. Here, everything is in memory anyway.
            int position = isSingleSegment ? 5 : 6;

            int dictionaryLength = (descriptor & 3) == 3 ? 4 : descriptor & 3;
            int contentSizeLength = contentSizeFlag == 0 ? (isSingleSegment ? 1 : 0) : 1 << contentSizeFlag;
            Check(position + dictionaryLength + contentSizeLength <= size, "it ends too early");
            for (int i = 0; i < dictionaryLength; i++)
            {
                if (data[position + i] != 0)
                {
                    throw new NotSupportedException("The Zstandard data needs a dictionary, which is not supported.");
                }
            }
            position += dictionaryLength;

            contentSize = contentSizeLength == 0 ? -1 : 0;
            for (int i = 0; i < contentSizeLength; i++)
            {
                contentSize |= (long)data[position + i] << 8 * i;
            }
            if (contentSizeLength == 2)
            {
                contentSize += 256;
            }
            Check(contentSizeLength == 0 || contentSize >= 0, "it has the wrong size");
            return position + contentSizeLength;
        }

        // --- Literals ---

        /// <summary>Reads the literals at the start of the block. Returns the position after them.</summary>
        private int ReadLiterals(int blockEnd)
        {
            Check(blockEnd >= 1, "a block is empty");
            int type = block[0] & 3;
            int sizeFormat = block[0] >> 2 & 3;
            // Everything after the block is old data or padding, so the header can be read before its length is checked
            ulong header = LittleEndian.ReadUInt64(block, 0);
            int size;
            int position;
            if (type < 2)
            {
                position = sizeFormat == 1 ? 2 : sizeFormat == 3 ? 3 : 1;
                size = position == 1 ? block[0] >> 3 : (int)(header >> 4 & (position == 2 ? 0xFFFu : 0xFFFFFu));
                Check(size <= MaxBlockSize && position + (type == 0 ? size : 1) <= blockEnd, "the literals are too long");
                if (type == 0) // Raw_Literals_Block
                {
                    SetLiterals(block, position, size);
                    return position + size;
                }
                Fill(literalBuffer, 0, size, block[position]); // RLE_Literals_Block
                SetLiterals(literalBuffer, 0, size);
                return position + 1;
            }

            int sizeBits = sizeFormat < 2 ? 10 : sizeFormat == 2 ? 14 : 18;
            ulong mask = (1UL << sizeBits) - 1;
            size = (int)(header >> 4 & mask);
            int compressedSize = (int)(header >> 4 + sizeBits & mask);
            position = sizeFormat < 2 ? 3 : sizeFormat + 2;
            int end = position + compressedSize;
            Check(size <= MaxBlockSize && end <= blockEnd, "the literals are too long");

            if (type == 2) // Compressed_Literals_Block: with a new table, otherwise (Treeless_Literals_Block) the last one is used again
            {
                position = ReadHuffmanTable(position, end);
            }
            Check(huffman.Bits > 0, "a table is missing");
            if (sizeFormat == 0)
            {
                huffman.Decode(block, position, end, literalBuffer, 0, size);
            }
            else
            {
                // 4 streams of the same length (the last one can be shorter), after the compressed sizes of the first 3
                int part = (size + 3) / 4;
                Check(end - position >= 10 && size >= 3 * part, "the literals are too short");
                int start = position + 6;
                for (int i = 0; i < 4; i++)
                {
                    int next = i == 3 ? end : start + (block[position + i * 2] | block[position + i * 2 + 1] << 8);
                    Check(next <= end, "the literals are too long");
                    huffman.Decode(block, start, next, literalBuffer, i * part, i == 3 ? size - 3 * part : part);
                    start = next;
                }
            }
            SetLiterals(literalBuffer, 0, size);
            return end;
        }

        private void SetLiterals(byte[] source, int start, int size)
        {
            literals = source;
            literalPosition = start;
            literalEnd = start + size;
        }

        /// <summary>
        /// Huffman_Tree_Description: a weight for every byte value (0 = is not used, a higher one = more common, so it has a
        /// shorter code). Returns the position after it.
        /// </summary>
        private int ReadHuffmanTable(int position, int end)
        {
            Check(position < end, "a table is missing");
            byte[] weights = new byte[256];
            int count;
            int header = block[position++];
            if (header >= 128)
            {
                // 4 bits for every weight
                count = header - 127;
                int length = (count + 1) / 2;
                Check(length <= end - position, "a table is too long");
                for (int i = 0; i < count; i++)
                {
                    weights[i] = (byte)(block[position + i / 2] >> (i % 2 == 0 ? 4 : 0) & 15);
                }
                position += length;
            }
            else
            {
                // Compressed with FSE. Two states take turns, until there are not enough bits left.
                int next = position + header;
                Check(next <= end, "a table is too long");
                position = weightTable.Read(block, position, next, 11);
                BackwardBits bits = new BackwardBits(block, position, next);
                uint state = bits.Read(weightTable.Log);
                uint other = bits.Read(weightTable.Log);
                Check(bits.Left >= 0, "a table is too short");
                for (count = 0; ;)
                {
                    Check(count < 254, "a table is too long");
                    FSEEntry entry = weightTable.Entries[state];
                    weights[count++] = entry.Symbol;
                    state = entry.Next + bits.Read(entry.Bits);
                    if (bits.Left < 0)
                    {
                        weights[count++] = weightTable.Entries[other].Symbol;
                        break;
                    }
                    uint swap = state;
                    state = other;
                    other = swap;
                }
                position = next;
            }
            huffman.Build(weights, count);
            return position;
        }

        // --- Sequences ---

        private void ReadSequences(int position, int end)
        {
            Check(position < end, "a block is too short");
            int count = block[position++];
            if (count >= 128)
            {
                Check(end - position >= 2, "a block is too short");
                count = count < 255 ? (count - 128 << 8) + block[position++] : block[position++] + (block[position++] << 8) + 0x7F00;
            }
            if (count == 0)
            {
                Check(position == end, "a block is too long");
            }
            else
            {
                Check(position < end, "a block is too short");
                int modes = block[position++];
                Check((modes & 3) == 0, "it uses an unknown feature");
                position = literalLengths.Read(block, position, end, modes >> 6);
                position = offsets.Read(block, position, end, modes >> 4 & 3);
                position = matchLengths.Read(block, position, end, modes >> 2 & 3);
                ExecuteSequences(count, new BackwardBits(block, position, end));
            }
            CopyLiterals(literalEnd - literalPosition); // the rest
        }

        private void ExecuteSequences(int count, BackwardBits bits)
        {
            FSETable literalTable = literalLengths.Current, offsetTable = offsets.Current, matchTable = matchLengths.Current;
            uint literalState = bits.Read(literalTable.Log);
            uint offsetState = bits.Read(offsetTable.Log);
            uint matchState = bits.Read(matchTable.Log);
            while (true)
            {
                FSEEntry literalEntry = literalTable.Entries[literalState];
                FSEEntry offsetEntry = offsetTable.Entries[offsetState];
                FSEEntry matchEntry = matchTable.Entries[matchState];

                // The codes stand for ranges of values, the position in the range follows as normal bits
                uint offset = (1u << offsetEntry.Symbol) + bits.Read(offsetEntry.Symbol);
                int matchLength = (int)(MatchLengthBase[matchEntry.Symbol] + bits.Read(MatchLengthBits[matchEntry.Symbol]));
                int literalLength = (int)(LiteralLengthBase[literalEntry.Symbol] + bits.Read(LiteralLengthBits[literalEntry.Symbol]));
                Check(bits.Left >= 0, "a block is too short");

                CopyLiterals(literalLength);
                CopyMatch(GetDistance(offset, literalLength), matchLength);

                if (--count == 0)
                {
                    break;
                }
                literalState = literalEntry.Next + bits.Read(literalEntry.Bits);
                matchState = matchEntry.Next + bits.Read(matchEntry.Bits);
                offsetState = offsetEntry.Next + bits.Read(offsetEntry.Bits);
            }
            Check(bits.Left == 0, "a block is too long");
        }

        /// <summary>The values 1 to 3 stand for one of the last distances (Repeat offsets), all others for a new one.</summary>
        private uint GetDistance(uint value, int literalLength)
        {
            // Right after another match, the last distance would make no sense: that match would just have been longer
            uint index = literalLength == 0 ? value + 1 : value;
            uint distance;
            if (value > 3)
            {
                distance = value - 3;
            }
            else if (index == 1)
            {
                return repeat1;
            }
            else if (index == 2)
            {
                distance = repeat2;
                repeat2 = repeat1;
                return repeat1 = distance;
            }
            else
            {
                distance = index == 3 ? repeat3 : repeat1 - 1;
            }
            repeat3 = repeat2;
            repeat2 = repeat1;
            return repeat1 = distance;
        }

        private void CopyLiterals(int length)
        {
            Check(length <= literalEnd - literalPosition, "there are not enough literals");
            CheckSpace(length);
            if (length > 16)
            {
                Buffer.BlockCopy(literals, literalPosition, output, written, length);
            }
            else
            {
                byte[] source = literals, target = output;
                int from = literalPosition, to = written;
                for (int i = 0; i < length; i++)
                {
                    target[to + i] = source[from + i];
                }
            }
            literalPosition += length;
            written += length;
        }

        private void CopyMatch(uint distance, int length)
        {
            Check(distance > 0 && distance <= (uint)written, "it refers to data before its start");
            CheckSpace(length);
            byte[] target = output;
            int to = written, from = written - (int)distance;
            if (length > 16 && distance >= (uint)length)
            {
                Buffer.BlockCopy(target, from, target, to, length);
            }
            else
            {
                // Also for a match that overlaps itself: it repeats what it has just written
                for (int i = 0; i < length; i++)
                {
                    target[to + i] = target[from + i];
                }
            }
            written += length;
        }

        private void CheckSpace(int length)
        {
            Check(length <= outputEnd - written, "it is bigger than expected");
        }

        // --- Tables of the format ---

        // For every code of a length: the smallest length, and the number of bits that are added to it
        private static readonly uint[] LiteralLengthBase =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536,
        };
        private static readonly byte[] LiteralLengthBits =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
        };
        private static readonly uint[] MatchLengthBase =
        {
            3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34,
            35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539,
        };
        private static readonly byte[] MatchLengthBits =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            1, 1, 1, 1, 2, 2, 3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
        };

        // Default distributions: how common the codes are if the data doesn't say it
        private static readonly FSETable DefaultLiteralLengths = new FSETable(6, new short[]
        {
            4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1,
        });
        private static readonly FSETable DefaultMatchLengths = new FSETable(6, new short[]
        {
            1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1, -1,
        });
        private static readonly FSETable DefaultOffsets = new FSETable(5, new short[]
        {
            1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1,
        });

        // --- Helpers ---

        private static void Fill(byte[] target, int start, int length, byte value)
        {
            for (int i = 0; i < length; i++)
            {
                target[start + i] = value;
            }
        }

        private static void Check(bool isValid, string problem)
        {
            if (!isValid)
            {
                throw Damaged(problem);
            }
        }

        private static InvalidDataException Damaged(string problem)
        {
            return new InvalidDataException("The Zstandard data is damaged: " + problem + ".");
        }

        /// <summary>Position of the highest bit that is set, 0 for the lowest one.</summary>
        private static int GetHighestBit(uint value)
        {
            int bit = 0;
            while ((value >>= 1) != 0)
            {
                bit++;
            }
            return bit;
        }

        /// <summary>
        /// Reads bits from the end of the data to its start. The last byte contains a 1 as the end mark, above it are only zeros.
        /// </summary>
        private struct BackwardBits
        {
            private readonly byte[] data;
            private readonly int start;

            public BackwardBits(byte[] data, int start, int end)
            {
                Check(start < end && data[end - 1] != 0, "the end of the codes is missing");
                this.data = data;
                this.start = start;
                Left = (end - start - 1) * 8 + GetHighestBit(data[end - 1]);
            }

            /// <summary>Number of bits that are not read yet. Negative if there were not enough of them.</summary>
            public int Left { get; private set; }

            /// <summary>Up to 32 bits. Missing ones at the start of the data count as 0.</summary>
            public uint Read(int count)
            {
                Left -= count;
                if (Left >= 0)
                {
                    return (uint)(BitConverter.ToUInt64(data, start + (Left >> 3)) >> (Left & 7) & (1UL << count) - 1);
                }
                int missing = -Left;
                return missing >= count ? 0 : (uint)((BitConverter.ToUInt64(data, start) & (1UL << count - missing) - 1) << missing);
            }
        }

        /// <summary>What to do in a state of FSE: output the symbol, then the next state is Next plus the value of the next bits.</summary>
        private struct FSEEntry
        {
            public ushort Next;
            public byte Symbol;
            public byte Bits;
        }

        private sealed class FSETable
        {
            private readonly int maxLog;

            public FSETable(int maxLog)
            {
                this.maxLog = maxLog;
                Entries = new FSEEntry[1 << maxLog];
            }

            public FSETable(int log, short[] probabilities) : this(log)
            {
                Log = log;
                Build(probabilities, probabilities.Length);
            }

            public FSEEntry[] Entries { get; }

            /// <summary>Accuracy_Log: the table has 2^Log states.</summary>
            public int Log { get; private set; }

            /// <summary>RLE_Mode: always the same symbol, without using any bits.</summary>
            public void SetSingle(byte symbol)
            {
                Log = 0;
                Entries[0] = new FSEEntry { Symbol = symbol };
            }

            /// <summary>FSE_Table_Description: how common every symbol is. Returns the position after it.</summary>
            public int Read(byte[] data, int position, int end, int maxSymbol)
            {
                Check(position < end, "a table is missing");
                Log = (data[position] & 15) + 5;
                Check(Log <= maxLog, "a table is too big");
                short[] probabilities = new short[maxSymbol + 1];
                int count = 0;
                int bit = position * 8 + 4;
                int remaining = 1 << Log; // the sum of all probabilities is the size of the table
                while (remaining > 0)
                {
                    Check(count <= maxSymbol, "a table has an unknown symbol");
                    Check(bit <= end * 8, "a table is too short");
                    // A value up to remaining + 1. As this is usually no power of 2, the lower values use one bit less.
                    int bits = GetHighestBit((uint)remaining + 1) + 1;
                    int value = (int)(LittleEndian.ReadUInt32(data, bit >> 3) >> (bit & 7)) & (1 << bits) - 1;
                    int half = (1 << bits - 1) - 1;
                    int threshold = (1 << bits) - 2 - remaining;
                    if ((value & half) < threshold)
                    {
                        value &= half;
                        bits--;
                    }
                    else if (value > half)
                    {
                        value -= threshold;
                    }
                    bit += bits;

                    // -1 means "less than 1", but it needs one state as well
                    int probability = value - 1;
                    probabilities[count++] = (short)probability;
                    remaining -= Math.Abs(probability);
                    if (probability == 0)
                    {
                        // Followed by the number of further symbols that are not used. 3 means that there is another number.
                        int repeat;
                        do
                        {
                            Check(bit <= end * 8, "a table is too short");
                            repeat = data[bit >> 3] + (data[(bit >> 3) + 1] << 8) >> (bit & 7) & 3;
                            bit += 2;
                            count += repeat;
                        }
                        while (repeat == 3);
                    }
                }
                int next = bit + 7 >> 3;
                Check(next <= end, "a table is too short");
                Build(probabilities, count);
                return next;
            }

            private void Build(short[] probabilities, int count)
            {
                int size = 1 << Log;
                int[] next = new int[count];
                // Symbols with less than 1 get the last states, all others are spread over the table
                int last = size;
                for (int symbol = 0; symbol < count; symbol++)
                {
                    next[symbol] = Math.Abs(probabilities[symbol]);
                    if (probabilities[symbol] < 0)
                    {
                        Entries[--last].Symbol = (byte)symbol;
                    }
                }
                int position = 0;
                for (int symbol = 0; symbol < count; symbol++)
                {
                    for (int i = 0; i < probabilities[symbol]; i++)
                    {
                        Entries[position].Symbol = (byte)symbol;
                        do
                        {
                            position = position + (size >> 1) + (size >> 3) + 3 & size - 1;
                        }
                        while (position >= last);
                    }
                }
                // A symbol with n states can be reached from every state: every one of them stands for a part of the table
                for (int state = 0; state < size; state++)
                {
                    int number = next[Entries[state].Symbol]++;
                    int bits = Log - GetHighestBit((uint)number);
                    Entries[state].Bits = (byte)bits;
                    Entries[state].Next = (ushort)((number << bits) - size);
                }
            }
        }

        /// <summary>The table for one of the three numbers of a sequence. Every block says where it comes from.</summary>
        private sealed class SequenceTable
        {
            private readonly FSETable own;
            private readonly FSETable predefined;
            private readonly int maxSymbol;

            public SequenceTable(int maxLog, uint[] bases, byte[] bits, FSETable predefined)
            {
                own = new FSETable(maxLog);
                this.predefined = predefined;
                maxSymbol = bases != null ? bases.Length - 1 : 31; // an offset has as many bits as its code says
            }

            public FSETable Current { get; private set; }

            public void Reset()
            {
                Current = null;
            }

            /// <summary>Returns the position after the description of the table (if there is one).</summary>
            public int Read(byte[] data, int position, int end, int mode)
            {
                switch (mode)
                {
                    case 0: // Predefined_Mode
                        Current = predefined;
                        return position;
                    case 1: // RLE_Mode
                        Check(position < end && data[position] <= maxSymbol, "a table has an unknown symbol");
                        own.SetSingle(data[position]);
                        Current = own;
                        return position + 1;
                    case 2: // FSE_Compressed_Mode
                        Current = own;
                        return own.Read(data, position, end, maxSymbol);
                    default: // Repeat_Mode
                        Check(Current != null, "a table is missing");
                        return position;
                }
            }
        }

        private sealed class HuffmanTable
        {
            private const int MaxBits = 11;

            // For every value of the next bits: the symbol, and above it the number of bits that belong to its code
            private readonly ushort[] entries = new ushort[1 << MaxBits];

            /// <summary>Length of the longest code, 0 if there is no table yet.</summary>
            public int Bits { get; private set; }

            public void Reset()
            {
                Bits = 0;
            }

            public void Build(byte[] weights, int count)
            {
                Bits = 0;
                // A weight stands for 2^(weight - 1) places in the table. The last weight is not stored, it fills the rest.
                int used = 0;
                for (int i = 0; i < count; i++)
                {
                    Check(weights[i] <= MaxBits, "a table is too big");
                    used += 1 << weights[i] >> 1;
                }
                Check(used > 0 && used < 1 << MaxBits, "a table has the wrong size");
                int bits = GetHighestBit((uint)used) + 1;
                int rest = (1 << bits) - used;
                Check((rest & rest - 1) == 0, "a table has the wrong size");
                weights[count++] = (byte)(GetHighestBit((uint)rest) + 1);

                int position = 0;
                for (int weight = 1; weight <= bits; weight++)
                {
                    for (int symbol = 0; symbol < count; symbol++)
                    {
                        if (weights[symbol] == weight)
                        {
                            ushort entry = (ushort)(symbol | bits + 1 - weight << 8);
                            for (int end = position + (1 << weight - 1); position < end; position++)
                            {
                                entries[position] = entry;
                            }
                        }
                    }
                }
                Bits = bits;
            }

            /// <summary>Decodes one stream. It must contain exactly the expected number of symbols.</summary>
            public void Decode(byte[] data, int start, int end, byte[] target, int position, int count)
            {
                Check(start < end && data[end - 1] != 0, "the end of the codes is missing");
                int left = (end - start - 1) * 8 + GetHighestBit(data[end - 1]);
                ushort[] table = entries;
                int bits = Bits;
                int mask = (1 << bits) - 1;
                int targetEnd = position + count;

                // As long as possible, 56 bits are read at once. That is enough for 5 symbols with 11 bits.
                while (left >= 56 && targetEnd - position >= 5)
                {
                    int next = left - 56;
                    ulong value = BitConverter.ToUInt64(data, start + (next >> 3)) >> (next & 7);
                    int available = 56;
                    for (int i = 0; i < 5; i++)
                    {
                        int entry = table[(int)(value >> available - bits) & mask];
                        target[position++] = (byte)entry;
                        available -= entry >> 8;
                    }
                    left = next + available;
                }
                while (position < targetEnd)
                {
                    int next = left - bits;
                    // At the start of the data, there can be less bits than the longest code has
                    int entry = next >= 0 ? table[(int)(LittleEndian.ReadUInt32(data, start + (next >> 3)) >> (next & 7)) & mask]
                        : table[(int)(LittleEndian.ReadUInt32(data, start) << -next) & mask];
                    target[position++] = (byte)entry;
                    left -= entry >> 8;
                    Check(left >= 0, "the literals are too short");
                }
                Check(left == 0, "the literals are too long");
            }
        }
    }
}
