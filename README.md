# GameCube Image Extractor (GCIE)
GCIE extracts and lists files in GameCube disc images (ISO/GCM, CISO, GCZ, RVZ), TGC files and RARC archives. By default, it extracts the Ocarina of Time, Master Quest and Majora's Mask ROMs supported by the Harbour Masters ports and verifies them against the lists of supported ROMs of Ship of Harkinian and 2 Ship 2 Harkinian. Any other file can be extracted by name, and all files can be listed. Existing N64 ROMs can be verified in the same way, for example ROMs dumped from a cartridge.

It is available as a [web app](#web-app), as a [program](#download) for Windows, Linux and macOS, and as a [PowerShell module](docs/PowerShell-Module.md).

RVZ images have to use Zstandard compression (the default of Dolphin) or none. RVZ images with bzip2 or LZMA and WIA images are not supported. Dolphin can convert them to ISO or to RVZ with Zstandard, or extract the TGC file that contains the ROM, which GCIE can then open.

## Web app
**<https://spodi.github.io/GCIE/>**

The web app runs in the browser and requires no installation. It finds, verifies and saves the ROMs of an image and shows all its files, which can be saved individually or as a ZIP of a whole folder. TGC files and RARC archives can be opened as well, and existing N64 ROMs can be verified. The image is only read locally and never uploaded. Files of compressed images are decompressed in the memory of the browser, so saving a whole disc as a ZIP can need more than 1 GB of it.

## Download
The archives are available on the [releases page](https://github.com/Spodi/GCIE/releases).

| System | Archive | Requirements |
|---|---|---|
| Windows 10 and 11 | `GCIE-<version>-win.zip` | None (.NET Framework 4.8 is part of Windows) |
| Linux (x64, Arm64) | `GCIE-<version>-linux-x64.tar.xz`<br>`GCIE-<version>-linux-arm64.tar.xz` | None (.NET is included) |
| macOS (Intel, Apple silicon) | `GCIE-<version>-osx-x64.tar.xz`<br>`GCIE-<version>-osx-arm64.tar.xz` | None (.NET is included) |
| Any | `GCIE-<version>-portable-net10.tar.xz` | [.NET Runtime](https://dotnet.microsoft.com/download) 10 or later |
| PowerShell | `GCIE-<version>-PowerShell.zip` | Windows PowerShell 5.1 or PowerShell 7 |

The portable archive is considerably smaller, but requires an installed .NET Runtime. GCIE is started with the included script (`./GCIE`) or with `dotnet GCIE.dll`.

The PowerShell archive does not contain the program, but the PowerShell module `GCIE` and example scripts (see [PowerShell module](docs/PowerShell-Module.md)).

> [!NOTE]
> macOS may block programs downloaded from the internet. In this case, remove the quarantine attribute in the extracted folder:
> ```
> xattr -d com.apple.quarantine GCIE
> ```

## Usage
On Windows, images and ROMs can be dragged onto `GCIE.exe`, also several at once. The extracted files are written to the folder of the dragged files. When dragging onto a shortcut to `GCIE.exe`, they are written to the folder set in the shortcut's "Start in" field instead. For a new shortcut, this is the folder of `GCIE.exe`.

Examples for the command line, run in the program folder:
```
./GCIE game.iso                                  # Extract the supported ROMs
./GCIE game.iso -Destination roms                # Extract the supported ROMs to the folder "roms"
./GCIE game.iso -ListFiles Text                  # Save a list of all files as FileList.txt
./GCIE game.iso -Extract "\.thp$"                # Extract all files matching a regular expression
./GCIE game.iso -Extract "zlp_f"                 # Extract a file stored inside a TGC file
./GCIE mario.szs -Extract .                      # Extract all files of a RARC archive
./GCIE rom.z64                                   # Verify an existing ROM
./GCIE game1.iso game2.iso rom.z64               # Process several files
```
This notation works in PowerShell on all platforms and in the shells of Linux and macOS. In the Windows Command Prompt (cmd), use `.\GCIE` or `GCIE` instead.

Output is written to the current folder, or to the folder specified with `-Destination`. Existing files are skipped with a warning, unless `-Force` is specified. All parameters are described in the [command line reference](docs/Command-Line.md).

## Documentation
- [Command line reference](docs/Command-Line.md): all parameters, exit codes, processing lists of files and JSON output
- [PowerShell module](docs/PowerShell-Module.md): cmdlets for scripts and pipelines
- [Using GCIE.Core in .NET projects](docs/Library.md): the library for other programs
- [Building from source](docs/Building.md): building, testing and releases

## PowerShell version
GCIE was originally developed as a PowerShell script (GCIE-PS), which remains available in the following branches:
- **powershell_2025**: the PowerShell script up to release 25.04.04. This version is no longer developed.
- **powershell_2026**: the revised PowerShell script on which this C# version is based. This version receives bug fixes and minor improvements only.

The first working C# port, based on an earlier version of the script, was created by xoascf (Amaro): https://github.com/xoascf/GCIE

## AI disclosure
- **powershell_2025** and older branches: written by Spodi without the use of AI.
- **powershell_2026**: based on powershell_2025, revised and extended with the assistance of AI (Claude).
- **C# version** (this branch): developed with AI (Claude) as a port of powershell_2026. Design decisions, review and testing by Spodi.

For code created without any AI involvement, use the branch powershell_2025.

## License
This project is licensed under the MIT License, see [LICENSE](LICENSE). The Linux and macOS archives (except the portable archive) include the .NET Runtime, which is also licensed under the MIT License. Its license and third-party notices are located in `licenses/dotnet/`. The web app includes it as well, its license texts are linked at the bottom of the page.
