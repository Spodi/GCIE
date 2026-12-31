using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace GCIE
{
    /// <summary>Big-endian reading and writing of integers (both GameCube and N64 store them this way).</summary>
    public static class BigEndian
    {
        public static uint ReadUInt32(byte[] source, int offset)
        {
            return (uint)(source[offset] << 24 | source[offset + 1] << 16 | source[offset + 2] << 8 | source[offset + 3]);
        }

        public static uint ReadUInt24(byte[] source, int offset)
        {
            return (uint)(source[offset] << 16 | source[offset + 1] << 8 | source[offset + 2]);
        }

        public static ulong ReadUInt64(byte[] source, int offset)
        {
            return (ulong)ReadUInt32(source, offset) << 32 | ReadUInt32(source, offset + 4);
        }

        public static void WriteUInt32(uint value, byte[] target, int offset)
        {
            target[offset] = (byte)(value >> 24);
            target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8);
            target[offset + 3] = (byte)value;
        }

        public static void WriteUInt24(uint value, byte[] target, int offset)
        {
            if (value > 0xFFFFFF)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The value exceeds the maximum of 16777215.");
            }
            target[offset] = (byte)(value >> 16);
            target[offset + 1] = (byte)(value >> 8);
            target[offset + 2] = (byte)value;
        }
    }

    public static class LittleEndian
    {
        public static uint ReadUInt32(byte[] value, int offset)
        {
            return (uint)(value[offset] | value[offset + 1] << 8 | value[offset + 2] << 16 | value[offset + 3] << 24);
        }

        public static ulong ReadUInt64(byte[] value, int offset)
        {
            return ReadUInt32(value, offset) | (ulong)ReadUInt32(value, offset + 4) << 32;
        }
    }

    /// <summary>
    /// Stream handling used by all classes of this library:
    ///  - Methods that take a PATH open the file themselves (once) and close it again.
    ///  - Methods that take a Stream only BORROW it: they never close, reopen or store it.
    /// </summary>
    public static class StreamUtil
    {
        /// <summary>Opens a file for reading (shared read access). Relative paths are resolved against the current directory.</summary>
        public static FileStream OpenRead(string path)
        {
            return new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        public static void AssertReadable(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }
            if (!stream.CanRead)
            {
                throw new ArgumentException("The stream is closed. Pass an open stream or use the overload that takes a path.", nameof(stream));
            }
            if (!stream.CanSeek)
            {
                throw new ArgumentException("The stream is not seekable.", nameof(stream));
            }
        }

        /// <summary>
        /// Reads until <paramref name="count"/> bytes are in the buffer or the end of the stream is reached.
        /// (Stream.Read is allowed to return fewer bytes than requested even if more data follows.)
        /// Returns the number of bytes read. This is only smaller than count at the end of the stream.
        /// </summary>
        public static int ReadBlock(Stream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, total, count - total);
                if (n <= 0)
                {
                    break;
                }
                total += n;
            }
            return total;
        }

        /// <summary>
        /// Reads from the given position and restores the old one afterwards. Returns the number of bytes read, which is only
        /// smaller than the buffer at the end of the stream.
        /// </summary>
        public static int ReadAt(Stream stream, long offset, byte[] buffer)
        {
            AssertReadable(stream);
            long position = stream.Position;
            try
            {
                stream.Seek(offset, SeekOrigin.Begin);
                return ReadBlock(stream, buffer, buffer.Length);
            }
            finally
            {
                stream.Seek(position, SeekOrigin.Begin);
            }
        }

        /// <summary>Returns the path of the file behind a stream, or null if it has none (e.g. a MemoryStream).</summary>
        public static string GetPath(Stream stream)
        {
            if (stream is GC.BlockStream blocks)
            {
                stream = blocks.File;
            }
            return stream is FileStream fs && HasPath(fs.Name) ? fs.Name : null;
        }

        /// <summary>FileStream.Name is not always a real path (it can be "[Unknown]" if the stream was created from a handle).</summary>
        public static bool HasPath(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            try
            {
                return Path.IsPathRooted(name);
            }
            catch (ArgumentException)
            {
                // .NET Framework throws on invalid path characters
                return false;
            }
        }
    }

    /// <summary>Encodings that .NET Framework always has, but .NET (Core) only after registering them.</summary>
    internal static class CodePages
    {
        public static Encoding Get(int codePage)
        {
            try
            {
                return Encoding.GetEncoding(codePage);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
            {
                // .NET (Core) only knows code pages after the provider is registered. It is part of the shared framework,
                // but not of netstandard2.0, so it is looked up at runtime instead of adding a package reference.
                // Applications that are trimmed register it themselves (see GCIE.Cli), then this point isn't reached.
                Type provider = Type.GetType("System.Text.CodePagesEncodingProvider, System.Text.Encoding.CodePages", false);
                PropertyInfo instance = provider?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                if (instance?.GetValue(null) is EncodingProvider p)
                {
                    Encoding.RegisterProvider(p);
                    return Encoding.GetEncoding(codePage);
                }
                throw new NotSupportedException("The encoding with code page " + codePage + " is not available.", e);
            }
        }

        /// <summary>Decodes a fixed-size text field: NUL padding and surrounding white space are trimmed.</summary>
        public static string GetFieldString(Encoding encoding, byte[] bytes, int index, int count)
        {
            return encoding.GetString(bytes, index, count).Trim('\0').Trim();
        }
    }

    /// <summary>
    /// Shift-JIS (code page 932), the text encoding of GameCube and N64 headers and file names. The game name of a
    /// GameCube disc is an exception, see DiscHeader.GameName.
    /// </summary>
    public static class ShiftJis
    {
        public static Encoding Encoding => CodePages.Get(932);

        public static string GetString(byte[] bytes, int index, int count)
        {
            return Encoding.GetString(bytes, index, count);
        }

        /// <summary>Decodes a fixed-size text field: NUL padding and surrounding white space are trimmed.</summary>
        public static string GetFieldString(byte[] bytes, int index, int count)
        {
            return CodePages.GetFieldString(Encoding, bytes, index, count);
        }
    }

    internal static class Platform
    {
        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        public static bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
    }

    /// <summary>
    /// How paths on disk are compared: case-insensitive on Windows and macOS (as their usual file systems NTFS and APFS
    /// are), case-sensitive on all other systems (Linux). Exceptions, like a case-sensitive APFS volume or a Windows
    /// folder with case sensitivity turned on, are not detected. Paths inside of an image are not affected by this.
    /// </summary>
    public static class PathComparison
    {
        public static readonly bool IgnoreCase = Platform.IsWindows || Platform.IsMacOS;

        /// <summary>For string.Equals, StartsWith and the like.</summary>
        public static StringComparison Comparison => IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>For dictionaries and sets of paths.</summary>
        public static StringComparer Comparer => IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }

    /// <summary>
    /// Which file names are possible in a folder. Windows has the strictest rules, no matter which file system is used. On
    /// other systems, almost every name is possible, except on file systems that are made for Windows.
    /// </summary>
    public static class FileNames
    {
        // As reported by .NET on Linux and macOS (msdos is every FAT there). fuseblk is NTFS or exFAT on Linux.
        private static readonly HashSet<string> WindowsFileSystems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msdos", "fat", "vfat", "exfat", "ntfs", "ntfs3", "ntfs-3g", "fuseblk",
        };

        /// <summary>Whether the names in this folder have to follow the rules of Windows. The folder does not have to exist yet.</summary>
        public static bool HasWindowsRules(string folder)
        {
            if (Platform.IsWindows)
            {
                return true;
            }
            try
            {
                string existing = Path.GetFullPath(folder);
                while (existing != null && !Directory.Exists(existing))
                {
                    existing = Path.GetDirectoryName(existing);
                }
                return existing != null && WindowsFileSystems.Contains(new DriveInfo(existing).DriveFormat);
            }
            catch (Exception)
            {
                // Unknown. At worst, single files can't be written.
                return false;
            }
        }

        /// <summary>
        /// Makes a name from an image safe as a single part of a path: "." and ".." would lead to another folder. With the
        /// rules of Windows, also replaces the characters that are not allowed there, and a dot or space at the end, which
        /// Windows would silently remove. The web app has the same rules for the names in a ZIP (safeName in zip.js).
        /// </summary>
        public static string GetSafeName(string name, bool windowsRules)
        {
            if (name.Length == 0 || name == "." || name == "..")
            {
                return "_";
            }
            if (!windowsRules)
            {
                return name;
            }
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] < ' ' || "<>:\"/\\|?*".IndexOf(chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            string safe = new string(chars);
            string trimmed = safe.TrimEnd('.', ' ');
            return trimmed.Length == safe.Length ? safe : trimmed + "_";
        }
    }

    /// <summary>Folders used by GCIE.</summary>
    public static class AppPaths
    {
        /// <summary>Environment variable that overrides the cache folder (e.g. for a portable setup or for tests).</summary>
        public const string CacheVariable = "GCIE_CACHE_DIR";

        /// <summary>
        /// Folder for files that GCIE writes itself (the lists of supported ROMs and the GitHub rate limits), in the usual place
        /// of the system: %LOCALAPPDATA%\GCIE on Windows, ~/Library/Caches/GCIE on macOS, $XDG_CACHE_HOME/GCIE or ~/.cache/GCIE
        /// on Linux. GCIE_CACHE_DIR overrides it. The folder is not created here, only when something is written.
        /// </summary>
        public static string CacheDirectory
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable(CacheVariable);
                if (!string.IsNullOrEmpty(custom))
                {
                    return Path.GetFullPath(custom);
                }
                if (Platform.IsWindows)
                {
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GCIE");
                }
                string home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrEmpty(home))
                {
                    home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }
                if (Platform.IsMacOS)
                {
                    return Path.Combine(home, "Library", "Caches", "GCIE");
                }
                // Linux and other Unix systems: XDG Base Directory Specification (only absolute paths are valid there)
                string xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
                if (!string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg))
                {
                    return Path.Combine(xdg, "GCIE");
                }
                return Path.Combine(home, ".cache", "GCIE");
            }
        }
    }

    public static class Errors
    {
        /// <summary>Errors often come wrapped in other exceptions. This returns the message of the innermost one.</summary>
        public static string GetInnerMessage(Exception e)
        {
            while (e.InnerException != null)
            {
                e = e.InnerException;
            }
            // .NET only says "Exception of type 'System.OutOfMemoryException' was thrown." here
            return e is OutOfMemoryException ? "Out of memory." : e.Message;
        }
    }

    internal static class ByteArrays
    {
        public static byte[] Slice(byte[] source, int offset, int count)
        {
            byte[] result = new byte[count];
            Buffer.BlockCopy(source, offset, result, 0, count);
            return result;
        }

        public static bool StartsWith(byte[] source, int offset, params byte[] value)
        {
            if (source.Length < offset + value.Length)
            {
                return false;
            }
            for (int i = 0; i < value.Length; i++)
            {
                if (source[offset + i] != value[i])
                {
                    return false;
                }
            }
            return true;
        }
    }
}
