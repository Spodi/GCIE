using System;
using System.Collections.Generic;
using System.IO;
using GCIE;
using N64;

namespace GC
{
    /// <summary>
    /// The N64 ROMs that GameCube releases contain, by their file name inside of the image, and the name they get when
    /// they are extracted. Names ignore case, like the hashtable keys in the PowerShell version.
    /// </summary>
    public static class KnownRoms
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "zlp_f.n64", "TLoZ-OoT-GC-EU.z64" },           // Ocarina of Time EU
            { "urazlp_f.n64", "TLoZ-OoT-MQ-GC-EU.z64" },     // Ocarina of Time - Master Quest EU
            { "zle_f.n64", "TLoZ-OoT-GC-US.z64" },           // Ocarina of Time US
            { "urazle_f.n64", "TLoZ-OoT-MQ-GC-US.z64" },     // Ocarina of Time - Master Quest US
            { "zlj_f.n64", "TLoZ-OoT-GC-JP.z64" },           // Ocarina of Time JP
            { "urazlj_f.n64", "TLoZ-OoT-MQ-GC-JP.z64" },     // Ocarina of Time - Master Quest JP
            { "120903_zelda.n64", "TLoZ-OoT-GC-CE-JP.z64" }, // Ocarina of Time Collector's Edition JP
            { "zelda2e.n64", "TLoZ-MM-GC-US.z64" },          // Majora's Mask US
        };

        /// <summary>The name for the extracted ROM, or null if the file is not a known ROM.</summary>
        public static string GetOutputName(string fileName)
        {
            return fileName != null && Names.TryGetValue(fileName, out string name) ? name : null;
        }

        /// <summary>All known file names inside of images.</summary>
        public static IEnumerable<string> FileNames => Names.Keys;
    }

    /// <summary>
    /// Writes files of images below a destination folder. Shared by the program and the PowerShell module, so both
    /// handle existing files and folders the same way:
    ///  - Existing files are skipped with a warning (null is returned), unless force is set.
    ///  - Folders are never overwritten, not even with force.
    ///  - A file that is in the place of a needed folder is skipped with a warning, with force it is replaced by the folder.
    ///  - Names that are not possible in the destination are changed (see FileNames). If that or anything else gives two files
    ///    of an image the same path, the second one gets a number, so it doesn't replace the first one with force.
    /// Any other problem throws, so the caller decides how to report it.
    /// </summary>
    public sealed class FileExporter : IDisposable
    {
        private readonly ILog log;
        private readonly string root;
        private readonly bool windowsRules;
        // Files that are in the way of a folder. Each one is only reported once.
        private readonly HashSet<string> blockingFiles = new HashSet<string>(PathComparison.Comparer);
        // The file each path was used for, to notice when another file of the same image gets the same path. Not the entry
        // itself, as that would keep the content of an archive in memory.
        private readonly Dictionary<string, (string Image, string FullName, long Offset, long Size)> targets;
        // Images opened by this exporter (for the overload without a stream), by path
        private readonly Dictionary<string, Stream> streams = new Dictionary<string, Stream>(PathComparison.Comparer);

        /// <param name="destination">Output folder (relative paths are resolved against the current directory). Created when needed.</param>
        public FileExporter(string destination, bool force, ILog log)
        {
            this.log = log ?? throw new ArgumentNullException(nameof(log));
            Destination = System.IO.Path.GetFullPath(destination);
            Force = force;
            root = Destination.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            windowsRules = FileNames.HasWindowsRules(Destination);
            targets = new Dictionary<string, (string, string, long, long)>(windowsRules ? StringComparer.OrdinalIgnoreCase : PathComparison.Comparer);
        }

        public string Destination { get; }
        public bool Force { get; }

        /// <summary>
        /// Path of an entry relative to the output folder: the folder structure of the image. Files inside a .tgc go into
        /// a folder named like the .tgc (including its extension). The extension of ROMs is only decided by Export, as it
        /// depends on their content (see GetRomExtension).
        /// </summary>
        public static string GetOutputRelativePath(FSEntry entry)
        {
            string leaf = entry.Name;
            string dir = entry.RelativePath.Trim('/');
            FSEntry parentFile = entry.GetParentFile();
            if (parentFile != null)
            {
                string tgcDir = GetOutputRelativePath(parentFile);
                dir = dir.Length > 0 ? tgcDir + "/" + dir : tgcDir;
            }
            return dir.Length > 0 ? dir + "/" + leaf : leaf;
        }

        /// <summary>Whether the file name has one of the extensions of N64 ROMs (.z64, .v64, .n64).</summary>
        public static bool IsRomFileName(string fileName)
        {
            // Not Path.GetExtension: in .NET Framework it throws if a name from an image has characters like "|"
            return fileName.EndsWith(".z64", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".v64", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".n64", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The extension that the N64 community uses for a byte order: .z64 for big-endian, .v64 for byte-swapped and
        /// .n64 for word-swapped (little-endian) ROMs. null if the order is unknown.
        /// </summary>
        public static string GetRomExtension(RomByteOrder order)
        {
            switch (order)
            {
                case RomByteOrder.BigEndian: return ".z64";
                case RomByteOrder.ByteSwapped: return ".v64";
                case RomByteOrder.WordSwapped: return ".n64";
                default: return null;
            }
        }

        /// <summary>Byte order of a file in the image, by its first 4 bytes. Borrows the stream and restores its position.</summary>
        public static RomByteOrder GetRomByteOrder(FileEntry entry, Stream stream)
        {
            if (entry.Size < 4)
            {
                return RomByteOrder.Unknown;
            }
            byte[] buffer = new byte[4];
            long position = stream.Position;
            try
            {
                stream.Seek(entry.FileOffset, SeekOrigin.Begin);
                if (StreamUtil.ReadBlock(stream, buffer, buffer.Length) < 4)
                {
                    return RomByteOrder.Unknown;
                }
            }
            finally
            {
                stream.Position = position;
            }
            return RomHeader.GetByteOrder(buffer);
        }

        /// <summary>
        /// Final path of an entry below the output folder. A ROM (a target name with a ROM extension) gets the extension
        /// of its byte order, so for example the big-endian ROMs of the GameCube releases, which are named .n64 there,
        /// are saved as .z64. ROMs with an unknown byte order keep their extension.
        /// </summary>
        public static string GetTargetPath(FileEntry entry, Stream stream, string relativePath = null)
        {
            if (relativePath == null)
            {
                relativePath = GetOutputRelativePath(entry);
            }
            if (IsRomFileName(relativePath))
            {
                string extension = GetRomExtension(GetRomByteOrder(entry, stream));
                if (extension != null)
                {
                    relativePath = System.IO.Path.ChangeExtension(relativePath, extension);
                }
            }
            return relativePath;
        }

        /// <summary>Opens the image of the entry itself (once per image, until Dispose).</summary>
        public FileInfo Export(FileEntry entry, string relativePath = null)
        {
            return Export(entry, GetStream(entry), relativePath);
        }

        /// <summary>
        /// The path below the output folder that Export uses, unless another file of the image already has it. Opens the image
        /// like Export.
        /// </summary>
        public string GetTargetPath(FileEntry entry, string relativePath = null)
        {
            return GetTargetPath(entry, GetStream(entry), relativePath ?? GetSafePath(entry));
        }

        /// <summary>GetOutputRelativePath with names that are possible in the destination.</summary>
        private string GetSafePath(FileEntry entry)
        {
            string[] parts = GetOutputRelativePath(entry).Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = FileNames.GetSafeName(parts[i], windowsRules);
            }
            return string.Join("/", parts);
        }

        /// <summary>
        /// Adds a number to the path if another file of the same image already uses it. The same file, or one of another
        /// image, gets the same path again and is handled like any other existing file.
        /// </summary>
        private string GetUniquePath(FileEntry entry, string relativePath)
        {
            (string Image, string FullName, long Offset, long Size) file = (entry.ImagePath, entry.FullName, entry.FileOffset, entry.Size);
            string path = relativePath;
            for (int number = 2; ; number++)
            {
                string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(Destination, path));
                if (!targets.TryGetValue(target, out (string Image, string FullName, long Offset, long Size) other) || other.Equals(file)
                    || !string.Equals(other.Image, file.Image, PathComparison.Comparison))
                {
                    targets[target] = file;
                    return path;
                }
                string extension = System.IO.Path.GetExtension(relativePath);
                path = relativePath.Substring(0, relativePath.Length - extension.Length) + " (" + number + ")" + extension;
            }
        }

        private Stream GetStream(FileEntry entry)
        {
            // Files of an archive are already in memory. This stream costs nothing and needs no Dispose.
            if (entry.IsInArchive || !StreamUtil.HasPath(entry.ImagePath))
            {
                return entry.OpenImage();
            }
            if (!streams.TryGetValue(entry.ImagePath, out Stream stream))
            {
                stream = entry.OpenImage();
                streams[entry.ImagePath] = stream;
            }
            return stream;
        }

        /// <summary>
        /// Writes one file. Borrows the stream of the image. relativePath defaults to GetOutputRelativePath(entry). ROMs
        /// get the extension of their byte order (see GetTargetPath). Names that are not possible in the destination are
        /// changed, but not in a given relativePath. A renamed file is reported with log.Info.
        /// Returns the written file, or null if it was skipped (a warning was logged then).
        /// </summary>
        public FileInfo Export(FileEntry entry, Stream stream, string relativePath = null)
        {
            relativePath = GetUniquePath(entry, GetTargetPath(entry, stream, relativePath ?? GetSafePath(entry)));
            string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(Destination, relativePath));
            // Never write outside of the output folder. GetSafePath already takes care of names like "..", so this is only for
            // a given relativePath. Compared like the file system: on Linux, "../OUT" next to "out" is another folder.
            if (!target.StartsWith(root, PathComparison.Comparison))
            {
                throw new InvalidDataException("The path \"" + relativePath + "\" points outside of the output folder.");
            }

            // A folder on the way to the target exists as a file: replace it with force, otherwise skip
            string blocking = GetBlockingFile(System.IO.Path.GetDirectoryName(target));
            if (blocking != null)
            {
                if (!Force)
                {
                    // One warning per blocking file, not one for every file that would be extracted below it
                    if (blockingFiles.Add(blocking))
                    {
                        log.Warning("Skipped the files in \"" + blocking.Substring(root.Length) + "\": a file with this name already exists. Use -Force to replace it with a folder.");
                    }
                    return null;
                }
                File.Delete(blocking);
            }
            // The other way round a folder is never deleted, not even with force: it could contain anything.
            if (Directory.Exists(target))
            {
                log.Warning("Skipped \"" + relativePath + "\": a folder with this name already exists. It is not replaced, not even with -Force.");
                return null;
            }

            try
            {
                FileInfo written = entry.WriteFile(stream, target, Force);
                ReportRename(entry, relativePath);
                return written;
            }
            catch (FileAlreadyExistsException)
            {
                log.Warning("Skipped \"" + relativePath + "\": the file already exists. Use -Force to overwrite it.");
                return null;
            }
        }

        /// <summary>A short note if the written file got another name than in the image, or if the name of a folder was changed.</summary>
        private void ReportRename(FileEntry entry, string relativePath)
        {
            string name = System.IO.Path.GetFileName(relativePath);
            string original = GetOutputRelativePath(entry);
            bool isOtherFolder = !string.Equals(relativePath, original, StringComparison.Ordinal)
                && string.Equals(relativePath, GetSafePath(entry), StringComparison.Ordinal);
            if (string.Equals(name, entry.Name, StringComparison.Ordinal) && !isOtherFolder)
            {
                return;
            }
            string message = "Saved \"" + entry.FullName + "\" as \"" + relativePath + "\"";
            // Explain a changed extension of a ROM, as it is not obvious why .n64 became .z64
            string extension = System.IO.Path.GetExtension(name);
            if (IsRomFileName(name) && !entry.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                message += string.Equals(extension, ".z64", StringComparison.OrdinalIgnoreCase) ? " (big-endian)"
                    : string.Equals(extension, ".v64", StringComparison.OrdinalIgnoreCase) ? " (byte-swapped)" : " (word-swapped)";
            }
            log.Info(message + ".");
        }

        /// <summary>
        /// Returns the first part of directory below the destination that exists as a file instead of a folder, or null.
        /// Example: a .tgc was extracted as a file before and is now extracted as a folder.
        /// </summary>
        private string GetBlockingFile(string directory)
        {
            // Fast path: the folder already exists (true for almost every file after the first one in a folder)
            if (Directory.Exists(directory))
            {
                return null;
            }
            string path = root;
            string relative = (directory + System.IO.Path.DirectorySeparatorChar).Length > root.Length ? directory.Substring(root.Length - 1) : "";
            foreach (string part in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                path = System.IO.Path.Combine(path, part);
                if (File.Exists(path))
                {
                    return path;
                }
                // Nothing below a missing folder can exist
                if (!Directory.Exists(path))
                {
                    return null;
                }
            }
            return null;
        }

        public void Dispose()
        {
            foreach (Stream stream in streams.Values)
            {
                stream.Dispose();
            }
            streams.Clear();
        }
    }
}
