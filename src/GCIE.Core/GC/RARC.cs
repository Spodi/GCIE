using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GCIE;

namespace GC
{
    /// <summary>The attributes of an entry in a RARC archive. The game uses them to decide how to load a file.</summary>
    [Flags]
    public enum RARCAttributes : byte
    {
        None = 0,
        File = 0x01,
        Directory = 0x02,
        /// <summary>The data of the file is compressed with Yaz0 or Yay0.</summary>
        Compressed = 0x04,
        PreloadToMRAM = 0x10,
        PreloadToARAM = 0x20,
        LoadFromDVD = 0x40,
        /// <summary>The compression is Yaz0 (set together with Compressed).</summary>
        Yaz0 = 0x80,
    }

    /// <summary>A file or folder in a RARC archive.</summary>
    public sealed class RARCEntry
    {
        // A field without a property, so serializers like ConvertTo-Json don't write the whole archive for every entry
        private readonly RARC archive;

        internal RARCEntry(RARC archive)
        {
            this.archive = archive;
        }

        /// <summary>Position in RARC.Entries.</summary>
        public int Index { get; internal set; }

        /// <summary>Position of the folder the entry is in, -1 for the top level.</summary>
        public int ParentIndex { get; internal set; }

        public string Name { get; internal set; }

        /// <summary>Path of the folder the entry is in, always ends with "/". The name of the top folder of the archive is not part of it.</summary>
        public string Path { get; internal set; }

        public string FullName => IsDirectory ? Path + Name + "/" : Path + Name;

        public RARCAttributes Attributes { get; internal set; }
        public bool IsDirectory => (Attributes & RARCAttributes.Directory) != 0;

        /// <summary>Offset of the file in the (decompressed) archive, 0 for a folder.</summary>
        public long Offset { get; internal set; }

        /// <summary>Size as it is stored in the archive, 0 for a folder. A file can be compressed on its own, see GetData.</summary>
        public uint Size { get; internal set; }

        /// <summary>The data exactly as it is stored in the archive. If it is compressed on its own, Yaz0 or Yay0 (see Attributes) can decompress it.</summary>
        public byte[] GetData()
        {
            if (IsDirectory)
            {
                throw new InvalidOperationException("\"" + FullName + "\" is a folder.");
            }
            return archive.GetData(this);
        }

        public override string ToString()
        {
            return FullName;
        }
    }

    /// <summary>
    /// A RARC archive ("Resource ARChive", .arc or .rarc, compressed also .szs for Yaz0 or .szp for Yay0), as used by many first-party games.
    /// In contrast to a TGC its files can't be read from the image directly if it is compressed. So the archive is loaded
    /// into memory completely (they are usually only some MB in size) and needs no open stream afterwards.
    /// Format: https://www.lumasworkshop.com/wiki/RARC_(File_Format), https://wiki.cloudmodding.com/tww/ARC
    /// </summary>
    public sealed class RARC
    {
        private static readonly byte[] Magic = { (byte)'R', (byte)'A', (byte)'R', (byte)'C' };
        private const int HeaderLength = 0x40;
        private const int NodeLength = 0x10;
        private const int EntryLength = 0x14;
        private const int MaxDepth = 100;

        private readonly byte[] data;
        // Full path of the archive if it was read from the disk
        private readonly string filePath;

        /// <summary>Whether the whole archive was compressed (with Yaz0 or Yay0).</summary>
        public bool IsCompressed { get; }

        /// <summary>Name of the top folder of the archive. It is not part of the paths, often it is just "archive".</summary>
        public string RootName { get; private set; }

        /// <summary>All files and folders. A folder always comes before its content.</summary>
        public RARCEntry[] Entries { get; }

        /// <summary>Number of files that are compressed on their own (see RARCEntry.GetData).</summary>
        public int CompressedFileCount => Entries.Count(e => !e.IsDirectory && (e.Attributes & RARCAttributes.Compressed) != 0);

        /// <summary>Text for the user about these files, or null if there are none.</summary>
        internal string GetCompressedFilesMessage()
        {
            int count = CompressedFileCount;
            return count == 0 ? null
                : count + (count == 1 ? " file in this archive is" : " files in this archive are") + " compressed individually. Extracted files stay compressed in this case.";
        }

        /// <summary>An archive on the disk.</summary>
        public RARC(string file) : this(ReadFile(file))
        {
            filePath = System.IO.Path.GetFullPath(file);
        }

        /// <summary>An archive that is a whole file. The stream is only borrowed.</summary>
        public RARC(Stream stream) : this(ReadAll(stream))
        {
            filePath = StreamUtil.GetPath(stream);
        }

        public RARC(FileInfo file) : this(file.FullName) { }

        /// <summary>An archive in an image. The stream of the image is only borrowed.</summary>
        public RARC(Stream stream, FileEntry entry) : this(ReadEntry(stream, entry)) { }

        /// <summary>An archive that is already in memory, for example one inside of another archive. The data is not copied.</summary>
        public RARC(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            this.data = Yaz0.IsCompressed(data) ? Yaz0.Decompress(data) : Yay0.IsCompressed(data) ? Yay0.Decompress(data) : data;
            IsCompressed = this.data != data;
            Entries = Read();
        }

        /// <summary>
        /// Whether the file name has one of the usual extensions of RARC archives (.arc, .rarc, .szs, .szp). Other formats use
        /// them, too, so only the content is certain (IsRARC). But that needs a read for every file, which is slow on hard disks.
        /// </summary>
        public static bool HasArchiveExtension(string fileName)
        {
            string extension = Path.GetExtension(fileName);
            return string.Equals(extension, ".arc", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".rarc", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".szs", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".szp", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether a file of an image is a RARC archive, compressed or not. Only reads a few bytes, the file name is not used.
        /// </summary>
        public static bool IsRARC(Stream stream, FileEntry entry)
        {
            StreamUtil.AssertReadable(stream);
            // For an archive that is not compressed or uses Yaz0, the first read is enough
            byte[] buffer = new byte[Yaz0.HeaderLength + 1 + Magic.Length];
            if (!TryRead(stream, entry, 0, buffer))
            {
                return false;
            }
            long offset = GetMagicOffset(buffer);
            if (offset + Magic.Length <= buffer.Length)
            {
                return ByteArrays.StartsWith(buffer, (int)offset, Magic);
            }
            buffer = new byte[Magic.Length];
            return TryRead(stream, entry, offset, buffer) && ByteArrays.StartsWith(buffer, 0, Magic);
        }

        /// <summary>Whether a whole file (not one in an image) is a RARC archive, compressed or not. Borrows the stream.</summary>
        public static bool IsRARC(Stream stream)
        {
            StreamUtil.AssertReadable(stream);
            return IsRARC(stream, new FileEntry { Size = (uint)Math.Min(stream.Length, uint.MaxValue) });
        }

        /// <summary>Whether the data of a file is a RARC archive, compressed or not.</summary>
        public static bool IsRARC(byte[] data)
        {
            if (data == null)
            {
                return false;
            }
            long offset = GetMagicOffset(data);
            return offset + Magic.Length <= data.Length && ByteArrays.StartsWith(data, (int)offset, Magic);
        }

        /// <summary>
        /// Where "RARC" has to be. Compression can only repeat at least 3 bytes that were already there, which is not possible
        /// within "RARC". So it is always stored unchanged: for Yaz0 after the first code byte, for Yay0 at the start of the
        /// part with the unchanged bytes.
        /// </summary>
        private static long GetMagicOffset(byte[] data)
        {
            return Yaz0.IsCompressed(data) ? Yaz0.HeaderLength + 1 : Yay0.IsCompressed(data) ? Yay0.GetBytesOffset(data) : 0;
        }

        private static bool TryRead(Stream stream, FileEntry entry, long offset, byte[] buffer)
        {
            if (offset + buffer.Length > entry.Size)
            {
                return false;
            }
            return StreamUtil.ReadAt(stream, entry.FileOffset + offset, buffer) == buffer.Length;
        }

        private static byte[] ReadFile(string file)
        {
            using (FileStream stream = StreamUtil.OpenRead(file))
            {
                return ReadAll(stream);
            }
        }

        private static byte[] ReadAll(Stream stream)
        {
            StreamUtil.AssertReadable(stream);
            return ReadPart(stream, 0, stream.Length, "Part of the archive could not be read.");
        }

        private static byte[] ReadEntry(Stream stream, FileEntry entry)
        {
            StreamUtil.AssertReadable(stream);
            return ReadPart(stream, entry.FileOffset, entry.Size, "Part of \"" + entry.FullName + "\" is missing from the image.");
        }

        private static byte[] ReadPart(Stream stream, long offset, long size, string missingMessage)
        {
            // Checked first, so a damaged size can't reserve gigabytes of memory
            if (offset + size > stream.Length)
            {
                throw new EndOfStreamException(missingMessage);
            }
            if (size > int.MaxValue / 2)
            {
                throw new InvalidDataException("The file is too big to be a RARC archive.");
            }
            byte[] result = new byte[size];
            stream.Seek(offset, SeekOrigin.Begin);
            if (StreamUtil.ReadBlock(stream, result, result.Length) != result.Length)
            {
                throw new EndOfStreamException(missingMessage);
            }
            return result;
        }

        /// <summary>
        /// The files of the archive in the same form as those of an image, without the folders. They can be written like them
        /// (FileEntry.WriteFile, FileExporter). FileOffset refers to the decompressed archive.
        /// </summary>
        public FileEntry[] GetFiles()
        {
            return Entries.Where(e => !e.IsDirectory).Select(e => new FileEntry(this)
            {
                ImagePath = filePath,
                Index = (uint)e.Index,
                RelativePath = e.Path,
                Name = e.Name,
                FileOffset = (uint)Math.Min(e.Offset, uint.MaxValue),
                Size = e.Size,
            }).ToArray();
        }

        /// <summary>The whole archive after decompressing it (not a copy). RARCEntry.Offset refers to this data.</summary>
        public byte[] GetArchiveData()
        {
            return data;
        }

        internal byte[] GetData(RARCEntry entry)
        {
            if (entry.Offset + entry.Size > data.Length)
            {
                throw new EndOfStreamException("Part of \"" + entry.FullName + "\" is missing from the archive.");
            }
            return ByteArrays.Slice(data, (int)entry.Offset, (int)entry.Size);
        }

        // --- Reading ---

        // The header (0x20 bytes) is followed by a second one with the positions of the tables. All positions in both are
        // relative to the second one.
        private const int TablesOffset = 0x20;
        private long dataOffset, entriesOffset, namesOffset, namesEnd;

        private RARCEntry[] Read()
        {
            if (data.Length < HeaderLength || !ByteArrays.StartsWith(data, 0, Magic))
            {
                throw new InvalidDataException("This is not a RARC archive.");
            }
            dataOffset = TablesOffset + (long)BigEndian.ReadUInt32(data, 0x0C);
            uint nodeCount = BigEndian.ReadUInt32(data, 0x20);
            long nodesOffset = GetTable(0x24, nodeCount, NodeLength);
            uint entryCount = BigEndian.ReadUInt32(data, 0x28);
            entriesOffset = GetTable(0x2C, entryCount, EntryLength);
            uint namesSize = BigEndian.ReadUInt32(data, 0x30);
            namesOffset = GetTable(0x34, namesSize, 1);
            namesEnd = namesOffset + namesSize;
            if (nodeCount == 0)
            {
                throw new InvalidDataException("The archive is damaged: it has no folders.");
            }

            List<RARCEntry> result = new List<RARCEntry>();
            RootName = GetName(BigEndian.ReadUInt32(data, (int)nodesOffset + 4));
            ReadFolder(result, nodesOffset, 0, -1, "/", entryCount, new bool[nodeCount], 0);
            return result.ToArray();
        }

        /// <summary>Position of a table, after checking that it is completely inside of the archive.</summary>
        private long GetTable(int field, uint count, int length)
        {
            long offset = TablesOffset + (long)BigEndian.ReadUInt32(data, field);
            if (offset + (long)count * length > data.Length)
            {
                throw new InvalidDataException("The archive is damaged or incomplete: one of its tables is outside of the file.");
            }
            return offset;
        }

        /// <summary>
        /// Every folder has a node, which points to its entries (they are in one piece). The entry of a subfolder
        /// points to the node of that folder.
        /// </summary>
        private void ReadFolder(List<RARCEntry> result, long nodesOffset, uint node, int parent, string path, uint entryCount, bool[] visited, int depth)
        {
            // Every folder has exactly one parent. Without this check a damaged archive could contain itself.
            if (node >= visited.Length || visited[node] || depth > MaxDepth)
            {
                throw new InvalidDataException("The archive is damaged: the folders \"" + path + "\" don't form a valid tree.");
            }
            visited[node] = true;
            int nodeOffset = (int)(nodesOffset + node * (long)NodeLength);
            int count = data[nodeOffset + 0x0A] << 8 | data[nodeOffset + 0x0B];
            uint first = BigEndian.ReadUInt32(data, nodeOffset + 0x0C);
            if ((long)first + count > entryCount)
            {
                throw new InvalidDataException("The archive is damaged: the folder \"" + path + "\" has more entries than the archive.");
            }

            for (int i = 0; i < count; i++)
            {
                int offset = (int)(entriesOffset + (first + i) * EntryLength);
                RARCEntry entry = new RARCEntry(this)
                {
                    Index = result.Count,
                    ParentIndex = parent,
                    Attributes = (RARCAttributes)data[offset + 4],
                    Name = GetName(BigEndian.ReadUInt24(data, offset + 5)),
                    Path = path,
                };
                uint position = BigEndian.ReadUInt32(data, offset + 8);
                if (entry.IsDirectory)
                {
                    // Links to the folder itself and to its parent
                    if (entry.Name == "." || entry.Name == "..")
                    {
                        continue;
                    }
                    result.Add(entry);
                    ReadFolder(result, nodesOffset, position, entry.Index, entry.FullName, entryCount, visited, depth + 1);
                }
                else
                {
                    entry.Offset = dataOffset + position;
                    entry.Size = BigEndian.ReadUInt32(data, offset + 0x0C);
                    result.Add(entry);
                }
            }
        }

        private string GetName(uint offset)
        {
            long start = namesOffset + offset;
            if (start >= namesEnd)
            {
                throw new InvalidDataException("The archive is damaged: a name is outside of the name table.");
            }
            int end = Array.IndexOf(data, (byte)0, (int)start, (int)(namesEnd - start));
            return ShiftJis.GetString(data, (int)start, (int)((end < 0 ? namesEnd : end) - start));
        }
    }
}
