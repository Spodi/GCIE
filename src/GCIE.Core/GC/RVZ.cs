using System;
using System.IO;
using System.Security.Cryptography;
using GCIE;

namespace GC
{
    /// <summary>
    /// RVZ, the current compressed format of Dolphin. The image is divided into groups, which are compressed on their own.
    /// Only GameCube discs with Zstandard (what Dolphin suggests) or without compression.
    /// Format: https://github.com/dolphin-emu/dolphin/blob/master/docs/WiaAndRvz.md
    /// </summary>
    public sealed class RVZStream : CompressedBlockStream
    {
        private const int FileHeaderLength = 0x48;
        private const int DiscHeaderLength = 0xD5; // without the data for LZMA
        private const int RawDataLength = 0x18;
        private const int GroupLength = 0x0C;
        private const uint Version = 0x01000000;
        private const uint CompressedFlag = 0x80000000;
        private const int MinGroupSize = 0x8000;
        private const int MaxGroupSize = 64 * 1024 * 1024;
        private const long MaxImageSize = 64L * 1024 * 1024 * 1024;
        private const int SectorSize = 0x8000;

        /// <summary>The start of the disc is not part of the groups, but stored in the header.</summary>
        private const int DiscStartOffset = 0x10;
        private const int DiscStartLength = 0x80;

        private readonly byte[] discStart;
        private readonly bool isCompressed;
        private readonly byte[] groups;       // the table with the position and the sizes of every group
        private readonly int[] groupOfBlock;  // the groups don't have to be in the order of the disc
        private readonly ZstandardDecoder decoder = new ZstandardDecoder();
        private readonly JunkGenerator junk = new JunkGenerator();
        // Grow if needed: the data as it is stored in the file, and before the junk data is added
        private byte[] input = new byte[0];
        private byte[] packed = new byte[0];

        public RVZStream(Stream file) : base(file)
        {
            // wia_file_head_t
            byte[] header = ReadPart(0, FileHeaderLength);
            CheckHash(header, FileHeaderLength - 20, header, FileHeaderLength - 20);
            if (BigEndian.ReadUInt32(header, 0x08) > Version)
            {
                throw new NotSupportedException("This RVZ image was made with a newer version of the format, which is not supported.");
            }
            long discSize = BigEndian.ReadUInt32(header, 0x0C);
            Length = ReadInt64(header, 0x24);
            Check(discSize >= DiscHeaderLength && discSize <= 0x1000);
            Check(Length > 0 && Length <= MaxImageSize);

            // wia_disc_t
            byte[] disc = ReadPart(FileHeaderLength, (int)discSize);
            CheckHash(disc, disc.Length, header, 0x10);
            if (BigEndian.ReadUInt32(disc, 0x00) == 2 || BigEndian.ReadUInt32(disc, 0x90) != 0)
            {
                throw new InvalidDataException("This is a Wii disc, not a GameCube disc.");
            }
            uint compression = BigEndian.ReadUInt32(disc, 0x04);
            if (compression != 0 && compression != 5)
            {
                string name = compression == 2 ? "bzip2" : compression == 3 ? "LZMA" : compression == 4 ? "LZMA2" : "an unknown compression";
                throw new NotSupportedException("RVZ images with " + name + " are not supported, only with Zstandard. Use Dolphin to convert the image.");
            }
            isCompressed = compression == 5;
            BlockSize = BigEndian.ReadUInt32(disc, 0x0C);
            Check(BlockSize >= MinGroupSize && BlockSize <= MaxGroupSize && BlockSize % SectorSize == 0);
            discStart = ByteArrays.Slice(disc, DiscStartOffset, DiscStartLength);

            // wia_raw_data_t: parts of the disc, each with a number of groups in a row. For a GameCube disc usually only one.
            long blocks = (Length + BlockSize - 1) / BlockSize;
            uint rawCount = BigEndian.ReadUInt32(disc, 0xB4);
            uint groupCount = BigEndian.ReadUInt32(disc, 0xC4);
            Check(rawCount <= blocks && groupCount <= blocks + rawCount);
            byte[] rawData = ReadTable(ReadInt64(disc, 0xB8), BigEndian.ReadUInt32(disc, 0xC0), (int)rawCount * RawDataLength);
            groups = ReadTable(ReadInt64(disc, 0xC8), BigEndian.ReadUInt32(disc, 0xD0), (int)groupCount * GroupLength);

            groupOfBlock = new int[blocks];
            for (int i = 0; i < groupOfBlock.Length; i++)
            {
                groupOfBlock[i] = -1;
            }
            for (int i = 0; i < rawCount; i++)
            {
                long start = ReadInt64(rawData, i * RawDataLength);
                long size = ReadInt64(rawData, i * RawDataLength + 8);
                uint firstGroup = BigEndian.ReadUInt32(rawData, i * RawDataLength + 16);
                uint count = BigEndian.ReadUInt32(rawData, i * RawDataLength + 20);
                Check(start >= 0 && size >= 0 && start <= Length && size <= Length - start);
                if (size == 0)
                {
                    continue;
                }
                long end = start + size;
                start -= start % SectorSize; // the first part starts after the start of the disc (0x80), but its group doesn't
                Check(start % BlockSize == 0 && (end == Length || end % BlockSize == 0));
                Check((end - start + BlockSize - 1) / BlockSize == count && (long)firstGroup + count <= groupCount);
                for (uint n = 0; n < count; n++)
                {
                    groupOfBlock[start / BlockSize + n] = (int)(firstGroup + n);
                }
            }
        }

        public override ImageFormat Format => ImageFormat.RVZ;
        public override long Length { get; }

        protected override bool ReadBlock(long block, byte[] target)
        {
            int index = groupOfBlock[block];
            if (index < 0)
            {
                throw Damaged("group " + block + " is missing");
            }
            // rvz_group_t
            long position = BigEndian.ReadUInt32(groups, index * GroupLength) * 4L;
            uint sizeAndFlag = BigEndian.ReadUInt32(groups, index * GroupLength + 4);
            uint packedSize = BigEndian.ReadUInt32(groups, index * GroupLength + 8);
            uint storedSize = sizeAndFlag & ~CompressedFlag;
            int size = (int)Math.Min(BlockSize, Length - block * BlockSize);

            if (storedSize == 0)
            {
                Array.Clear(target, 0, size); // only zeros
            }
            else
            {
                // Data that would get bigger by the compression is stored without it, so more than this is not possible
                Check(storedSize <= BlockSize * 2 && packedSize <= BlockSize * 2, block);
                Resize(ref input, (int)storedSize);
                if (!TryReadFile(position, input, (int)storedSize))
                {
                    return false;
                }
                byte[] data = input;
                int length = (int)storedSize;
                if ((sizeAndFlag & CompressedFlag) != 0)
                {
                    Check(isCompressed, block);
                    data = target;
                    if (packedSize != 0)
                    {
                        Resize(ref packed, (int)packedSize);
                        data = packed;
                    }
                    try
                    {
                        length = decoder.Decompress(input, (int)storedSize, data, packedSize != 0 ? (int)packedSize : size);
                    }
                    catch (InvalidDataException e)
                    {
                        throw new InvalidDataException("The RVZ data is damaged: group " + block + " can't be decompressed.", e);
                    }
                }
                Check(length == (packedSize != 0 ? packedSize : size), block);
                if (packedSize != 0)
                {
                    Unpack(data, length, target, size, block);
                }
                else if (data != target)
                {
                    Buffer.BlockCopy(data, 0, target, 0, size);
                }
            }
            if (block == 0)
            {
                Buffer.BlockCopy(discStart, 0, target, 0, Math.Min(DiscStartLength, size));
            }
            return true;
        }

        /// <summary>
        /// RVZ packing: normal data takes turns with junk data. That is what the unused space of a disc is filled with. It looks
        /// random, so it can't be compressed, but it can be generated again. Only the start values are stored.
        /// </summary>
        private void Unpack(byte[] data, int length, byte[] target, int size, long block)
        {
            int position = 0, written = 0;
            while (position < length)
            {
                Check(length - position >= 4, block);
                uint header = BigEndian.ReadUInt32(data, position);
                position += 4;
                uint count = header & 0x7FFFFFFF;
                Check(count <= size - written, block);
                if (count == header)
                {
                    Check(count <= length - position, block);
                    Buffer.BlockCopy(data, position, target, written, (int)count);
                    position += (int)count;
                }
                else
                {
                    Check(length - position >= JunkGenerator.SeedLength, block);
                    // The junk data starts anew in every sector. BlockSize is a multiple of that, so the block doesn't matter.
                    junk.Start(data, position, written % SectorSize);
                    junk.Read(target, written, (int)count);
                    position += JunkGenerator.SeedLength;
                }
                written += (int)count;
            }
            Check(written == size, block);
        }

        // --- Helpers ---

        private byte[] ReadTable(long position, uint storedSize, int size)
        {
            if (size == 0)
            {
                return new byte[0];
            }
            Check(position >= 0 && storedSize > 0 && storedSize <= 2L * size + 1024);
            byte[] data = ReadPart(position, (int)storedSize);
            if (!isCompressed)
            {
                Check(data.Length >= size);
                return data;
            }
            byte[] table = new byte[size];
            try
            {
                Check(decoder.Decompress(data, data.Length, table, size) == size);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException("The RVZ header is damaged: a table can't be decompressed.", e);
            }
            return table;
        }

        private byte[] ReadPart(long position, int size)
        {
            byte[] data = new byte[size];
            if (position > File.Length || !TryReadFile(position, data, size))
            {
                throw new EndOfStreamException("The image is incomplete: a part of the RVZ header is missing.");
            }
            return data;
        }

        private static void CheckHash(byte[] data, int count, byte[] expected, int offset)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                if (!ByteArrays.StartsWith(expected, offset, sha1.ComputeHash(data, 0, count)))
                {
                    throw new InvalidDataException("The RVZ header is damaged: its checksum is wrong.");
                }
            }
        }

        private static long ReadInt64(byte[] data, int offset)
        {
            return (long)BigEndian.ReadUInt32(data, offset) << 32 | BigEndian.ReadUInt32(data, offset + 4);
        }

        private static void Resize(ref byte[] buffer, int size)
        {
            if (buffer.Length < size)
            {
                buffer = new byte[size];
            }
        }

        private static void Check(bool isValid)
        {
            if (!isValid)
            {
                throw new InvalidDataException("The RVZ header is damaged: its values don't fit together.");
            }
        }

        private static void Check(bool isValid, long block)
        {
            if (!isValid)
            {
                throw Damaged("the size of group " + block + " is wrong");
            }
        }

        private static InvalidDataException Damaged(string problem)
        {
            return new InvalidDataException("The RVZ data is damaged: " + problem + ".");
        }

        /// <summary>
        /// The random numbers that Nintendo filled unused space with: a lagged Fibonacci generator. Every new value is an older
        /// one combined with (XOR) another one 32 places later. It works on 521 values at once.
        /// </summary>
        private sealed class JunkGenerator
        {
            public const int SeedLength = SeedCount * 4;
            private const int SeedCount = 17;
            private const int Count = 521;
            private const int Lag = 32;

            private readonly uint[] values = new uint[Count];
            private int position; // in bytes

            /// <summary>Starts with the values from the image and skips a number of bytes.</summary>
            public void Start(byte[] seed, int offset, int skip)
            {
                for (int i = 0; i < SeedCount; i++)
                {
                    values[i] = BigEndian.ReadUInt32(seed, offset + i * 4);
                }
                for (int i = SeedCount; i < Count; i++)
                {
                    values[i] = values[i - 17] << 23 ^ values[i - 16] >> 9 ^ values[i - 1];
                }
                for (int i = 0; i < Count; i++)
                {
                    // The output has the bytes at the bits 24, 18 (not 16), 8 and 0. Moved to their final place right here, as
                    // XOR gives the same result afterwards. The lowest byte is the first one in memory.
                    uint value = values[i];
                    values[i] = value >> 24 | value >> 18 << 8 & 0xFF00 | value << 8 & 0xFF0000 | value << 24;
                }
                for (int i = 0; i < 4; i++)
                {
                    Advance();
                }
                position = skip;
                while (position >= Count * 4)
                {
                    Advance();
                    position -= Count * 4;
                }
            }

            public void Read(byte[] target, int offset, int count)
            {
                while (count > 0)
                {
                    int part = Math.Min(count, Count * 4 - position);
                    Buffer.BlockCopy(values, position, target, offset, part);
                    position += part;
                    offset += part;
                    count -= part;
                    if (position == Count * 4)
                    {
                        Advance();
                        position = 0;
                    }
                }
            }

            private void Advance()
            {
                for (int i = 0; i < Lag; i++)
                {
                    values[i] ^= values[i + Count - Lag];
                }
                for (int i = Lag; i < Count; i++)
                {
                    values[i] ^= values[i - Lag];
                }
            }
        }
    }
}
