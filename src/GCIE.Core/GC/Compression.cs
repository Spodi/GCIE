using System;
using System.IO;
using GCIE;

namespace GC
{
    /// <summary>
    /// Yaz0, a simple compression used for many files of first-party games (often RARC archives, then named .szs or .arc).
    /// Format: https://hitmen.c02.at/files/yagcd/yagcd/chap16.html
    /// </summary>
    public static class Yaz0
    {
        /// <summary>"Yaz0", size of the decompressed data (4 bytes) and 8 unused bytes.</summary>
        public const int HeaderLength = 16;

        /// <summary>Whether the data starts with the magic number of Yaz0.</summary>
        public static bool IsCompressed(byte[] data)
        {
            return Decompressor.HasMagic(data, (byte)'z');
        }

        public static byte[] Decompress(byte[] data)
        {
            if (!IsCompressed(data))
            {
                throw new InvalidDataException("The data is not compressed with Yaz0.");
            }
            // Everything is mixed in one stream
            int position = HeaderLength;
            return Decompressor.Run("Yaz0", data, ref position, ref position, ref position);
        }
    }

    /// <summary>
    /// Yay0, the older variant of Yaz0 (for example in Luigi's Mansion, there for RARC archives named .szp). The data is
    /// the same, but sorted into three parts.
    /// </summary>
    public static class Yay0
    {
        /// <summary>"Yay0", size of the decompressed data, position of the copies and position of the single bytes (4 bytes each).</summary>
        public const int HeaderLength = 16;

        /// <summary>Whether the data starts with the magic number of Yay0.</summary>
        public static bool IsCompressed(byte[] data)
        {
            return Decompressor.HasMagic(data, (byte)'y');
        }

        /// <summary>Position of the bytes that are taken over unchanged, according to the header.</summary>
        internal static uint GetBytesOffset(byte[] data)
        {
            return BigEndian.ReadUInt32(data, 12);
        }

        public static byte[] Decompress(byte[] data)
        {
            if (!IsCompressed(data))
            {
                throw new InvalidDataException("The data is not compressed with Yay0.");
            }
            int codes = HeaderLength;
            // Positions outside of the data (also negative ones after the conversion) are noticed when they are read
            int copies = unchecked((int)BigEndian.ReadUInt32(data, 8));
            int bytes = unchecked((int)GetBytesOffset(data));
            return Decompressor.Run("Yay0", data, ref codes, ref copies, ref bytes);
        }
    }

    /// <summary>What Yaz0 and Yay0 have in common.</summary>
    internal static class Decompressor
    {
        private const int HeaderLength = 16;

        // The best possible case: one code byte and eight copies with 3 bytes each become 8 * 273 bytes
        private const int MaxRatio = 8 * 273 / 25 + 1;

        public static bool HasMagic(byte[] data, byte variant)
        {
            return data != null && data.Length >= HeaderLength && ByteArrays.StartsWith(data, 0, (byte)'Y', (byte)'a', variant, (byte)'0');
        }

        /// <summary>
        /// Decompresses the data. codes, copies and bytes are the positions the three kinds of data are read from. For Yaz0 all
        /// of them are the same variable, so reading one kind moves on the others, too.
        /// </summary>
        public static byte[] Run(string format, byte[] data, ref int codes, ref int copies, ref int bytes)
        {
            uint size = BigEndian.ReadUInt32(data, 4);
            // Checked first, so a damaged size can't reserve gigabytes of memory
            if (size > int.MaxValue || size > (long)(data.Length - HeaderLength) * MaxRatio)
            {
                throw new InvalidDataException("The " + format + " data is damaged or incomplete: " + data.Length + " bytes can't contain " + size + " bytes.");
            }
            byte[] output = new byte[size];
            int written = 0;
            try
            {
                while (written < output.Length)
                {
                    // Every bit of the code byte, from the highest to the lowest, stands for one step
                    int code = data[codes++];
                    for (int mask = 0x80; mask != 0 && written < output.Length; mask >>= 1)
                    {
                        if ((code & mask) != 0)
                        {
                            // 1: one byte that is taken over unchanged
                            output[written++] = data[bytes++];
                            continue;
                        }
                        // 0: repeat bytes that were already written. 4 bits length, 12 bits distance and, if the length is 0,
                        // another byte for longer ones.
                        int pair = data[copies] << 8 | data[copies + 1];
                        copies += 2;
                        int length = pair >> 12;
                        length = length != 0 ? length + 2 : data[bytes++] + 0x12;
                        int source = written - (pair & 0xFFF) - 1;
                        if (source < 0)
                        {
                            throw new InvalidDataException("The " + format + " data is damaged: it refers to data before its start.");
                        }
                        // Byte by byte, because the copy can overlap itself: "repeat the last byte 100 times" has a distance of 1
                        for (int end = Math.Min(written + length, output.Length); written < end;)
                        {
                            output[written++] = output[source++];
                        }
                    }
                }
            }
            catch (IndexOutOfRangeException)
            {
                throw new EndOfStreamException("The " + format + " data is incomplete: it ends before everything is decompressed.");
            }
            return output;
        }
    }
}
