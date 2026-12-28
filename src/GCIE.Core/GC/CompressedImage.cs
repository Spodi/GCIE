using System;
using System.IO;
using System.IO.Compression;
using GCIE;

namespace GC
{
    /// <summary>
    /// An image that is stored in blocks, as a stream of the uncompressed image. So everything else can read it like an ISO:
    /// all offsets (e.g. FileEntry.FileOffset) refer to the uncompressed image. Only the blocks that are needed are read.
    /// Open it with ImageFile.OpenRead. The stream of the file is closed together with this one.
    /// </summary>
    public abstract class BlockStream : Stream
    {
        protected BlockStream(Stream file)
        {
            StreamUtil.AssertReadable(file);
            File = file;
        }

        /// <summary>The file with the blocks.</summary>
        internal Stream File { get; }

        /// <summary>Format of the file (not of the image in it).</summary>
        public abstract ImageFormat Format { get; }

        protected long BlockSize { get; set; }

        /// <summary>
        /// Reads a part of one block, never beyond its end. Returns the number of bytes read, 0 if the file ends before them.
        /// </summary>
        protected abstract int ReadPart(long block, int start, byte[] target, int offset, int count);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (offset < 0 || count < 0 || count > buffer.Length - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            int total = 0;
            while (total < count && Position < Length)
            {
                int start = (int)(Position % BlockSize);
                int part = (int)Math.Min(Math.Min(count - total, BlockSize - start), Length - Position);
                int read = ReadPart(Position / BlockSize, start, buffer, offset + total, part);
                total += read;
                Position += read;
                if (read < part)
                {
                    break; // the file is truncated
                }
            }
            return total;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? Position + offset : Length + offset;
            if (position < 0)
            {
                throw new IOException("The position is before the start of the stream.");
            }
            return Position = position;
        }

        /// <summary>Fills target from the given position of the file. false if the file ends before that.</summary>
        protected bool TryReadFile(long position, byte[] target, int count)
        {
            File.Seek(position, SeekOrigin.Begin);
            return StreamUtil.ReadBlock(File, target, count) == count;
        }

        private bool closed;

        public override long Position { get; set; }
        public override bool CanRead => !closed;
        public override bool CanSeek => !closed;
        public override bool CanWrite => false;
        public override void Flush() { }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            closed = true;
            if (disposing)
            {
                File.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>An image whose blocks have to be decompressed as a whole. The last one is kept, as most reads continue in it.</summary>
    public abstract class CompressedBlockStream : BlockStream
    {
        private byte[] current;
        private long currentBlock = -1;

        protected CompressedBlockStream(Stream file) : base(file) { }

        /// <summary>Decompresses a block into target, which has the size of a block. false if the file ends before that.</summary>
        protected abstract bool ReadBlock(long block, byte[] target);

        protected override int ReadPart(long block, int start, byte[] target, int offset, int count)
        {
            if (block != currentBlock)
            {
                currentBlock = -1; // in case of an error, the buffer has parts of both blocks
                current = current ?? new byte[BlockSize];
                if (!ReadBlock(block, current))
                {
                    return 0;
                }
                currentBlock = block;
            }
            Array.Copy(current, start, target, offset, count);
            return count;
        }
    }

    /// <summary>
    /// CISO ("compact ISO"): not compressed, but blocks that only consist of zeros or unused data are left out. After the magic
    /// number and the block size, the header has one byte for every possible block: 1 if it is stored.
    /// The stored blocks follow in their original order. Layout as in Dolphin (Source/Core/DiscIO/CISOBlob.cpp).
    /// </summary>
    public sealed class CISOStream : BlockStream
    {
        private const int HeaderLength = 0x8000;
        private const int MapOffset = 8;

        // Position of every block among the stored ones, -1 if it is left out
        private readonly int[] stored = new int[HeaderLength - MapOffset];

        public CISOStream(Stream file) : base(file)
        {
            byte[] header = new byte[HeaderLength];
            if (!TryReadFile(0, header, HeaderLength))
            {
                throw new EndOfStreamException("The image is incomplete: it ends within the CISO header.");
            }
            BlockSize = LittleEndian.ReadUInt32(header, 4);
            if (BlockSize == 0 || BlockSize > int.MaxValue)
            {
                throw new InvalidDataException("The CISO header is damaged: the block size of " + BlockSize + " bytes is not possible.");
            }
            int count = 0;
            for (int i = 0; i < stored.Length; i++)
            {
                stored[i] = header[MapOffset + i] == 1 ? count++ : -1;
            }
        }

        public override ImageFormat Format => ImageFormat.CISO;

        /// <summary>The biggest possible size. The format doesn't store the size of the original image.</summary>
        public override long Length => stored.Length * BlockSize;

        protected override int ReadPart(long block, int start, byte[] target, int offset, int count)
        {
            int index = stored[block];
            if (index < 0)
            {
                Array.Clear(target, offset, count);
                return count;
            }
            File.Seek(HeaderLength + index * BlockSize + start, SeekOrigin.Begin);
            return File.Read(target, offset, count);
        }
    }

    /// <summary>
    /// GCZ, the old compressed format of Dolphin: every block is compressed on its own (zlib), or stored unchanged if that
    /// would not be smaller. Layout as in Dolphin (Source/Core/DiscIO/CompressedBlob.cpp).
    /// </summary>
    public sealed class GCZStream : CompressedBlockStream
    {
        private const int HeaderLength = 0x20;
        private const ulong StoredFlag = 1UL << 63;
        private const int MaxBlockSize = 64 * 1024 * 1024;

        private readonly ulong[] offsets; // of the blocks, relative to dataOffset, with one more for the end of the last block
        private readonly uint[] checksums;
        private readonly long dataOffset;
        private readonly byte[] input;

        public GCZStream(Stream file) : base(file)
        {
            byte[] header = new byte[HeaderLength];
            if (!TryReadFile(0, header, HeaderLength))
            {
                throw new EndOfStreamException("The image is incomplete: it ends within the GCZ header.");
            }
            ulong compressedSize = LittleEndian.ReadUInt64(header, 0x08);
            ulong size = LittleEndian.ReadUInt64(header, 0x10);
            BlockSize = LittleEndian.ReadUInt32(header, 0x18);
            uint count = LittleEndian.ReadUInt32(header, 0x1C);
            // Everything is checked before it decides how much memory is reserved
            if (BlockSize == 0 || BlockSize > MaxBlockSize || size > (ulong)count * (ulong)BlockSize || compressedSize >= StoredFlag)
            {
                throw new InvalidDataException("The GCZ header is damaged: its sizes don't fit together.");
            }
            dataOffset = HeaderLength + count * 12L;
            if (dataOffset > file.Length)
            {
                throw new EndOfStreamException("The image is incomplete: it ends within the GCZ header.");
            }
            Length = (long)size;

            byte[] tables = new byte[count * 12L];
            if (!TryReadFile(HeaderLength, tables, tables.Length))
            {
                throw new EndOfStreamException("The image is incomplete: it ends within the GCZ header.");
            }
            offsets = new ulong[count + 1L];
            checksums = new uint[count];
            for (int i = 0; i < count; i++)
            {
                offsets[i] = LittleEndian.ReadUInt64(tables, i * 8);
                checksums[i] = LittleEndian.ReadUInt32(tables, (int)count * 8 + i * 4);
            }
            offsets[count] = compressedSize;
            input = new byte[BlockSize];
        }

        public override ImageFormat Format => ImageFormat.GCZ;
        public override long Length { get; }

        protected override bool ReadBlock(long block, byte[] target)
        {
            bool isStored = (offsets[block] & StoredFlag) != 0;
            ulong start = offsets[block] & ~StoredFlag;
            ulong end = offsets[block + 1] & ~StoredFlag;
            // 6 bytes are the header and the checksum of zlib
            if (end < start || end - start > (ulong)BlockSize || (isStored ? end - start != (ulong)BlockSize : end - start <= 6))
            {
                throw new InvalidDataException("The GCZ data is damaged: the position of block " + block + " is wrong.");
            }
            int size = (int)(end - start);
            byte[] data = isStored ? target : input;
            // Not above the end of the file, so the sum can't be too big either
            if (start > (ulong)File.Length || !TryReadFile(dataOffset + (long)start, data, size))
            {
                return false;
            }
            if (GetAdler32(data, size) != checksums[block])
            {
                throw new InvalidDataException("The GCZ data is damaged: the checksum of block " + block + " is wrong.");
            }
            if (!isStored)
            {
                // DeflateStream doesn't know the 2 bytes of the zlib header (ZLibStream does, but .NET Framework doesn't have it)
                using (MemoryStream compressed = new MemoryStream(input, 2, size - 2, false))
                using (DeflateStream inflate = new DeflateStream(compressed, CompressionMode.Decompress))
                {
                    if (StreamUtil.ReadBlock(inflate, target, target.Length) != target.Length)
                    {
                        throw new InvalidDataException("The GCZ data is damaged: block " + block + " is too short.");
                    }
                }
            }
            return true;
        }

        private static uint GetAdler32(byte[] data, int count)
        {
            const uint Modulus = 65521;
            uint a = 1, b = 0;
            for (int i = 0; i < count;)
            {
                // The most bytes that can be added before b is too big for 32 bits
                int end = Math.Min(count, i + 5552);
                for (; i < end; i++)
                {
                    a += data[i];
                    b += a;
                }
                a %= Modulus;
                b %= Modulus;
            }
            return b << 16 | a;
        }
    }
}
