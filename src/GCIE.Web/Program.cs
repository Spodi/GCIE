using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using System.Threading.Tasks;
using GC;
using N64;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

namespace GCIE.Web
{
    /// <summary>
    /// What the web page can call. Everything goes back and forth as JSON text. Usually, the data of the files never passes
    /// through here: the page gets their offsets and cuts them out of the image itself. Only for a compressed image, it gets
    /// them from ReadImage.
    /// </summary>
    public static partial class Program
    {
        private static readonly ILog log = new ConsoleLog();
        private static SupportedRoms lists = new SupportedRoms();
        private static Stream image; // the compressed image that is open, otherwise null
        private static byte[] buffer = new byte[0];

        public static void Main()
        {
            // The trimmer can't see the lookup at runtime in GCIE.Core, so the code pages are registered here (Shift-JIS)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>
        /// Reads an image (GCM/ISO, TGC), a RARC archive or a ROM. Returns the ROMs with their position in the file and, for an
        /// image or archive, all entries of its file system (see AddEntries and OpenArchive). ImageSize is only there for a
        /// compressed image: all offsets refer to the uncompressed one, so the page has to use ReadImage.
        /// </summary>
        [JSExport]
        internal static string Open(string name, [JSMarshalAs<JSType.Number>] long size)
        {
            image = null;
            Stream stream = new BrowserFileStream(size);
            JsonObject result = new JsonObject { { "FileName", name } };
            RomByteOrder order = size >= 4 ? RomHeader.GetByteOrder(stream) : RomByteOrder.Unknown;
            if (order != RomByteOrder.Unknown || name.EndsWith(".z64", StringComparison.OrdinalIgnoreCase))
            {
                result["Kind"] = "N64 ROM";
                result["Files"] = 1;
                result["Roms"] = new List<object> { DescribeRom(stream, name, null, 0, size, order) };
                return Json.Serialize(result, false);
            }

            FSEntry[] tree;
            stream = ImageFile.Decompress(stream);
            BlockStream compressed = stream as BlockStream;
            switch (ImageFile.GetFormat(stream))
            {
                case ImageFormat.GCM:
                    Disc disc = new Disc(stream);
                    tree = disc.Entries;
                    result["Kind"] = "GameCube disc image";
                    result["GameName"] = disc.Header.GameName;
                    result["GameCode"] = disc.Header.GameCode.ToString();
                    result["Region"] = disc.Header.GameCode.Region;
                    break;
                case ImageFormat.TGC:
                    tree = new TGC(stream).Entries;
                    result["Kind"] = "TGC image";
                    break;
                case ImageFormat.Unknown when compressed == null:
                    // A single file, so its content can decide and not only the extension
                    if (!RARC.IsRARC(stream, new FileEntry { Size = (uint)Math.Min(size, uint.MaxValue) }))
                    {
                        throw new InvalidDataException("This file is not supported. GCIE reads GameCube images (ISO, GCM, CISO, GCZ, RVZ, TGC), RARC archives and N64 ROMs.");
                    }
                    RARC archive = ReadArchive(stream);
                    result["Kind"] = "RARC archive";
                    result["Files"] = archive.Entries.Count(e => !e.IsDirectory);
                    result["Roms"] = new List<object>();
                    result["Entries"] = DescribeArchive(archive);
                    return Json.Serialize(result, false);
                default:
                    throw new InvalidDataException("This image does not contain a GameCube disc.");
            }
            if (compressed != null)
            {
                image = stream;
                result["Kind"] += " (" + compressed.Format + ")";
                result["ImageSize"] = stream.Length;
            }

            FileEntry[] files = FSEntry.Flatten(tree).OfType<FileEntry>().ToArray();
            result["Files"] = files.Length;
            List<object> roms = new List<object>();
            foreach (FileEntry file in files)
            {
                string romName = KnownRoms.GetOutputName(file.Name);
                if (romName != null)
                {
                    roms.Add(DescribeRom(stream, TryRead(() => FileExporter.GetTargetPath(file, stream, romName), romName), file.FullName, file.FileOffset, file.Size,
                        TryRead(() => FileExporter.GetRomByteOrder(file, stream), RomByteOrder.Unknown)));
                }
            }
            result["Roms"] = roms;
            List<object> entries = new List<object>();
            AddEntries(entries, tree, -1, stream);
            result["Entries"] = entries;
            return Json.Serialize(result, false);
        }

        /// <summary>
        /// Passes a part of the compressed image that was opened last to the page (with setData). Returns null, or the reason if
        /// this part of the image is damaged or missing. Everything else that goes wrong (e.g. not enough memory) is thrown.
        /// </summary>
        [JSExport]
        internal static string ReadImage([JSMarshalAs<JSType.Number>] long offset, int size)
        {
            if (image == null)
            {
                throw new InvalidOperationException("No compressed image is open.");
            }
            if (buffer.Length < size)
            {
                buffer = new byte[size];
            }
            image.Seek(offset, SeekOrigin.Begin);
            try
            {
                if (StreamUtil.ReadBlock(image, buffer, size) != size)
                {
                    return "Part of this file is missing from the image.";
                }
            }
            catch (InvalidDataException e)
            {
                return e.Message;
            }
            SetData(buffer.AsSpan(0, size));
            return null;
        }

        /// <summary>
        /// Adds the entries and those of every TGC below it. Every entry is an array to keep the text short, there can be
        /// thousands: position of the parent in the list (-1 = top level), kind (see GetKind and "D" folder, "T" readable TGC), name,
        /// and for files size, offset, name to save it as (or null, see FileExporter.GetTargetPath) and why a .tgc is not
        /// readable (or null).
        /// </summary>
        private static void AddEntries(List<object> list, FSEntry[] entries, int parent, Stream stream)
        {
            // Position in the list by the index in this file system. A folder always comes before its content.
            Dictionary<uint, int> positions = new Dictionary<uint, int> { { 0, parent } };
            foreach (FSEntry entry in entries)
            {
                int position = list.Count;
                int entryParent = positions[entry.ParentDirIndex];
                if (entry is FileEntry file)
                {
                    string target = TryRead(() => FileExporter.GetTargetPath(file, stream, file.Name), file.Name);
                    list.Add(new List<object>
                    {
                        entryParent, entry is TGC ? "T" : GetKind(entry.Name), entry.Name, (long)file.Size, (long)file.FileOffset,
                        target != file.Name ? target : null, file.LoadError,
                    });
                    if (entry is TGC tgc)
                    {
                        AddEntries(list, tgc.Entries, position, stream);
                    }
                }
                else
                {
                    positions[entry.Index] = position;
                    list.Add(new List<object> { entryParent, "D", entry.Name });
                }
            }
        }

        /// <summary>
        /// "A" for a file that is probably an archive, going by its name only: it is not read before the user opens it, as an
        /// image can contain hundreds of them. "F" for every other file.
        /// </summary>
        private static string GetKind(string name) => RARC.HasArchiveExtension(name) ? "A" : "F";

        /// <summary>
        /// Reads a RARC archive. Returns its entries like Open does. Their offsets refer to the data of the archive. If it was
        /// compressed, the page gets the decompressed data with setData first.
        /// </summary>
        [JSExport]
        internal static string OpenArchive([JSMarshalAs<JSType.Number>] long size)
        {
            using (BrowserFileStream stream = new BrowserFileStream(size))
            {
                return Json.Serialize(DescribeArchive(ReadArchive(stream)), false);
            }
        }

        /// <summary>Reads a file that is a RARC archive and passes its data to the page if it was compressed.</summary>
        private static RARC ReadArchive(Stream stream)
        {
            byte[] data = new byte[stream.Length];
            stream.Seek(0, SeekOrigin.Begin);
            if (StreamUtil.ReadBlock(stream, data, data.Length) != data.Length)
            {
                throw new EndOfStreamException("Part of the file could not be read.");
            }
            RARC archive = new RARC(data);
            if (archive.IsCompressed)
            {
                SetData(archive.GetArchiveData());
            }
            return archive;
        }

        /// <summary>The entries as in AddEntries, followed by the compression of a file that is compressed on its own (or null).</summary>
        private static List<object> DescribeArchive(RARC archive)
        {
            return archive.Entries.Select(e => (object)(e.IsDirectory
                ? new List<object> { e.ParentIndex, "D", e.Name }
                : new List<object> { e.ParentIndex, GetKind(e.Name), e.Name, (long)e.Size, e.Offset, null, null, GetCompression(e.Attributes) })).ToList();
        }

        private static string GetCompression(RARCAttributes attributes)
        {
            return (attributes & RARCAttributes.Compressed) == 0 ? null : (attributes & RARCAttributes.Yaz0) != 0 ? "Yaz0" : "Yay0";
        }

        [JSImport("setData", "worker.js")]
        private static partial void SetData([JSMarshalAs<JSType.MemoryView>] Span<byte> data);

        /// <summary>
        /// Loads the lists of supported ROMs, from GitHub if the ones the page kept are older than an hour.
        /// Returns { Cache: text for the page to keep, Available, Complete }.
        /// </summary>
        [JSExport]
        internal static async Task<string> LoadLists(string cached)
        {
            SupportedRoms old = null;
            if (!string.IsNullOrEmpty(cached))
            {
                try
                {
                    old = SupportedRoms.Parse(cached);
                }
                catch (FormatException e)
                {
                    log.Warning("Could not read the saved lists of supported ROMs. " + e.Message);
                }
            }
            lists = old != null && old.Hashes.Count > 0 && !old.IsOutdated ? old : await SupportedRoms.UpdateAsync(old, FetchText, log);
            return Json.Serialize(new JsonObject
            {
                { "Cache", lists.Hashes.Count > 0 ? lists.Serialize() : null },
                { "Available", lists.Hashes.Count > 0 },
                { "Complete", !lists.UpdateFailed },
            }, false);
        }

        /// <summary>The lists that contain the SHA1, as an array of texts. LoadLists has to be called before.</summary>
        [JSExport]
        internal static string Match(string sha1)
        {
            return Json.Serialize(lists.Find(sha1).Select(m => m.ToString()).ToList(), false);
        }

        // .NET can't wait for a download in the browser, so it is left to the browser itself
        [JSImport("fetchText", "worker.js")]
        private static partial Task<string> FetchText(string uri);

        /// <summary>
        /// For details that are not necessary: if the ROM is in a damaged part of a compressed image, only the ROM can't be saved,
        /// and the user sees why then. All other files are not affected.
        /// </summary>
        private static T TryRead<T>(Func<T> read, T fallback)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException)
            {
                log.Warning(e.Message);
                return fallback;
            }
        }

        private static JsonObject DescribeRom(Stream stream, string name, string path, long offset, long size, RomByteOrder order)
        {
            JsonObject rom = new JsonObject
            {
                { "Name", name }, { "Path", path }, { "Offset", offset }, { "Size", size }, { "ByteOrder", order.ToString() },
                { "InFile", offset + size <= stream.Length },
            };
            if ((order == RomByteOrder.BigEndian || order == RomByteOrder.Unknown) && size >= RomHeader.Length)
            {
                byte[] buffer = new byte[RomHeader.Length];
                stream.Seek(offset, SeekOrigin.Begin);
                if (TryRead(() => StreamUtil.ReadBlock(stream, buffer, buffer.Length), 0) == buffer.Length)
                {
                    RomHeader header = new RomHeader(buffer);
                    rom["GameName"] = header.GameName;
                    rom["GameCode"] = header.GameCode.ToString();
                    rom["Region"] = header.GameCode.Region;
                    rom["Version"] = header.Version;
                }
            }
            return rom;
        }
    }

    /// <summary>Messages for the console of the browser.</summary>
    internal sealed class ConsoleLog : ILog
    {
        public void Info(string message) => Console.WriteLine(message);
        public void Verbose(string message) => Console.WriteLine(message);
        public void Warning(string message) => Console.WriteLine("WARNING: " + message);
        public void Error(string message) => Console.Error.WriteLine(message);
    }
}
