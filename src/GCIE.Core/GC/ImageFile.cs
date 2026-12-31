using System;
using System.IO;
using System.Linq;
using GCIE;

namespace GC
{
    public static class ImageFile
    {
        /// <summary>
        /// Detects the format of a file by the magic numbers at its start. The file extension is not used.
        /// Magic numbers as in Dolphin (Source/Core/DiscIO).
        /// </summary>
        public static ImageFormat GetFormat(string path)
        {
            using (FileStream stream = StreamUtil.OpenRead(path))
            {
                return GetFormat(stream);
            }
        }

        public static ImageFormat GetFormat(FileInfo file)
        {
            return GetFormat(file.FullName);
        }

        /// <summary>Borrows the stream: reads from the start and restores the position afterwards.</summary>
        public static ImageFormat GetFormat(Stream stream)
        {
            byte[] buffer = new byte[0x20];
            int read = StreamUtil.ReadAt(stream, 0, buffer);
            if (read < 4)
            {
                return ImageFormat.Unknown;
            }

            // Container formats: magic number at offset 0
            if (ByteArrays.StartsWith(buffer, 0, 0xAE, 0x0F, 0x38, 0xA2)) { return ImageFormat.TGC; }
            if (ByteArrays.StartsWith(buffer, 0, 0x01, 0xC0, 0x0B, 0xB1)) { return ImageFormat.GCZ; }
            if (ByteArrays.StartsWith(buffer, 0, (byte)'C', (byte)'I', (byte)'S', (byte)'O')) { return ImageFormat.CISO; }
            if (ByteArrays.StartsWith(buffer, 0, (byte)'W', (byte)'I', (byte)'A', 0x01)) { return ImageFormat.WIA; }
            if (ByteArrays.StartsWith(buffer, 0, (byte)'R', (byte)'V', (byte)'Z', 0x01)) { return ImageFormat.RVZ; }
            if (read < 0x20)
            {
                return ImageFormat.Unknown;
            }

            // Plain GameCube disc image: magic number in the disc header
            if (ByteArrays.StartsWith(buffer, 0x1C, DiscHeader.Magic)) { return ImageFormat.GCM; }
            return ImageFormat.Unknown;
        }

        /// <summary>
        /// Opens an image for reading. A CISO, GCZ or RVZ image is decompressed while it is read (see BlockStream), all others are
        /// returned as they are. Use GetFormat with the stream to get the format of the content.
        /// </summary>
        public static Stream OpenRead(string path)
        {
            FileStream file = StreamUtil.OpenRead(path);
            try
            {
                return Decompress(file);
            }
            catch (Exception)
            {
                file.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Like OpenRead, for a file that is already open: returns a BlockStream for a compressed image (closing it also closes
        /// the file), otherwise the same stream.
        /// </summary>
        public static Stream Decompress(Stream file)
        {
            ImageFormat format = GetFormat(file);
            switch (format)
            {
                case ImageFormat.CISO: return new CISOStream(file);
                case ImageFormat.GCZ: return new GCZStream(file);
                case ImageFormat.RVZ: return new RVZStream(file);
                case ImageFormat.WIA: throw new NotSupportedException(GetNotSupportedMessage(format));
                default: return file;
            }
        }

        /// <summary>Whether OpenRead can read files of this format.</summary>
        public static bool CanRead(ImageFormat format)
        {
            return format != ImageFormat.Unknown && format != ImageFormat.WIA;
        }

        /// <summary>Text for the user about a compressed format that can't be read.</summary>
        public static string GetNotSupportedMessage(ImageFormat format)
        {
            return format + " images are not supported. Use Dolphin to convert the image to ISO, or to extract the TGC file you need.";
        }
    }

    /// <summary>
    /// What is in a GameCube image, no matter if it is a disc or a TGC file, or if it is compressed. TGC files in it are always
    /// read, also nested ones. For everybody who doesn't know the kind of the image beforehand.
    /// </summary>
    public sealed class ImageContent
    {
        /// <summary>The disc, or null if the image is a TGC file.</summary>
        public Disc Disc { get; private set; }

        /// <summary>The TGC file, or null if the image is a disc.</summary>
        public TGC TGC { get; private set; }

        /// <summary>Format of the content: GCM for a disc, or TGC.</summary>
        public ImageFormat Format => Disc != null ? ImageFormat.GCM : ImageFormat.TGC;

        /// <summary>The format the image is compressed with, or null.</summary>
        public ImageFormat? Compression { get; private set; }

        /// <summary>The entries of the top file system. Those of a TGC in it are only in the TGC.</summary>
        public FSEntry[] Entries => Disc != null ? Disc.Entries : TGC.Entries;

        private ImageContent() { }

        /// <summary>Borrows the stream, which has to be from ImageFile.OpenRead or ImageFile.Decompress.</summary>
        public static ImageContent Read(Stream stream)
        {
            ImageContent content = new ImageContent { Compression = (stream as BlockStream)?.Format };
            switch (ImageFile.GetFormat(stream))
            {
                case ImageFormat.GCM: content.Disc = new Disc(stream); break;
                case ImageFormat.TGC: content.TGC = new TGC(stream); break;
                default: throw new InvalidDataException("This image does not contain a GameCube disc.");
            }
            return content;
        }

        /// <summary>All files, including TGC files and their content.</summary>
        public FileEntry[] GetAllFiles()
        {
            return FSEntry.Flatten(Entries).OfType<FileEntry>().ToArray();
        }

        /// <summary>
        /// Warns about every .tgc that could not be read. Otherwise its content (e.g. the ROMs) would be missing without any hint.
        /// </summary>
        public void ReportUnreadableTGCs(ILog log)
        {
            foreach (FileEntry entry in GetAllFiles().Where(e => e.LoadError != null))
            {
                log.Warning("Could not read \"" + entry.FullName + "\" as TGC. " + entry.LoadError + " It is treated as a normal file.");
            }
        }
    }
}
