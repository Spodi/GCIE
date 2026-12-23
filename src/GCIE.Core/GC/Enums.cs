using System.IO;

namespace GC
{
    /// <summary>SystemIDs are very incomplete, so they aren't really used (GameCode.SystemID is a plain string).</summary>
    public enum SystemID
    {
        GameCube = 0x47,    // G
        Demo = 0x44,        // D: demo discs and the Ocarina of Time Master Quest disc (YAGCD: maybe emulated/ported/promotional titles)
        GBAPlayer = 0x55,   // U: Game Boy Player start-up disc
        Promotional = 0x50, // P: promotional discs (Dolphin wiki, WiiBrew)
    }

    /// <summary>
    /// Region codes (4th character of the game code). Names follow the GameID page of the Dolphin wiki and Dolphin's
    /// source code (DiscIO/Enums.cpp). Retail GameCube discs only use a few of them (mostly E, J, P, D, F, I, S, H, U, X);
    /// the others come from the Wii and its Virtual Console and are listed so that their names are known.
    /// GameCode.RegionCode always keeps the letter itself.
    /// </summary>
    public enum RegionCode
    {
        All = 0x41,                 // A
        Unknown_B = 0x42,           // B: Wii, a single Virtual Console title (North America)
        Unknown_C = 0x43,           // C
        Germany = 0x44,             // D
        NorthAmerica = 0x45,        // E: Korea on GameCube discs from revision 0x30 on (Dolphin), not covered by this enum
        France = 0x46,              // F
        Unknown_G = 0x47,           // G
        Netherlands = 0x48,         // H: also other European languages
        Italy = 0x49,               // I
        Japan = 0x4a,               // J
        Korea = 0x4b,               // K
        Import_JapanToPAL = 0x4c,   // L: Wii
        Import_USAToPAL = 0x4d,     // M: Wii
        Import_JapanToNTSC = 0x4e,  // N: Wii
        Unknown_O = 0x4f,           // O
        Europe = 0x50,              // P: Europe and other PAL regions such as Australia
        Import_JapanToKorea = 0x51, // Q: Wii Virtual Console
        Russia = 0x52,              // R
        Spain = 0x53,               // S
        Import_USAToKorea = 0x54,   // T: Wii Virtual Console
        Australia = 0x55,           // U: also other European languages, e.g. the European Master Quest disc
        Scandinavia = 0x56,         // V
        Korea_W = 0x57,             // W: Korea on GameCube (Dolphin), Taiwan/Hong Kong/Macau on the Wii
        Special_X = 0x58,           // X: other European languages or US special releases
        Special_Y = 0x59,           // Y: like X
        Special_Z = 0x5a,           // Z: like X
    }

    /// <summary>Type of an FST entry, as stored in its directory flag.</summary>
    public enum FSEntryType
    {
        File = 0,
        Directory = 1,
    }

    /// <summary>
    /// File formats that ImageFile.GetFormat() can tell apart. Only GCM and TGC can be read by this library.
    /// The compressed formats are recognized to be able to give a helpful error message, as they can contain GameCube discs.
    /// Wii-only formats (plain Wii discs, WBFS) are not recognized on purpose and return Unknown.
    /// </summary>
    public enum ImageFormat
    {
        Unknown, // none of the formats below (or the file is too short)
        GCM,     // uncompressed GameCube disc image (iso / gcm)
        TGC,     // standalone TGC file
        GCZ,     // Dolphin's compressed format
        CISO,    // compact ISO
        WIA,     // Wii ISO Archive (despite its name it can contain GameCube discs, too)
        RVZ,     // Dolphin's variant of WIA
    }

    /// <summary>Thrown by FileEntry.WriteFile() if the target exists and force is not set.</summary>
    public class FileAlreadyExistsException : IOException
    {
        public string File { get; }

        public FileAlreadyExistsException() : base("File already exists.") { }

        public FileAlreadyExistsException(string file) : base("\"" + file + "\" already exists.")
        {
            File = file;
        }
    }
}
