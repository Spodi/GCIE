# Command line reference
[Back to the README](../README.md)

If the program folder is in the `PATH`, GCIE can be called by name from any folder.

```
GCIE [-FileIn] <file> [<file> ...] [-NoPause] [-NoUpdate] [-JsonLines] [-Force] [-Destination <folder>] [-Verbose]
GCIE [-FileIn] <file> -ListFiles <Text|Json|JsonLines> [-Force] [-Destination <folder>] [-Verbose]
GCIE [-FileIn] <file> -Extract <regex> [-NoPause] [-NoUpdate] [-JsonLines] [-TGCAsFile] [-Force] [-Destination <folder>] [-Verbose]
GCIE [-FileIn] <file> -LiteralExtract <path> [<path> ...] [-NoPause] [-NoUpdate] [-JsonLines] [-Force] [-Destination <folder>] [-Verbose]
GCIE -UpdateHashes [-Verbose]
```

## Supported files
GCIE detects the type of each file from its content, the file extension is not relevant:
- **GameCube disc image or TGC file:** Without `-ListFiles`, `-Extract` or `-LiteralExtract`, the supported ROMs are extracted, named by game and region (for example `TLoZ-OoT-GC-EU.z64`) and verified. Compressed images are decompressed while they are read, without a temporary file. The reported offsets refer to the uncompressed image. The supported image formats are listed in the [README](../README.md).
- **RARC archive (usually `.arc`, `.szs` or `.szp`):** The files are listed or extracted with `-ListFiles`, `-Extract` or `-LiteralExtract`, in the same way as those of an image. Archives compressed with Yaz0 or Yay0 are supported. The reported offsets refer to the decompressed archive. Archives inside of an image are treated as normal files, so they have to be extracted first. A file that is compressed individually inside of an archive is extracted without decompressing it.
- **N64 ROM:** The ROM is verified. The SHA-1 hash, the N64 header and one `Match` line per list that contains the ROM (port, version of the list and ROM name) are displayed. ROMs are recognized by their first bytes, or by the extensions `.z64`, `.v64` and `.n64`. The N64 header is only displayed for ROMs in big-endian byte order (z64).
- **Any other file:** An error is reported for this file, and GCIE continues with the remaining files.

## Parameters
Parameter names are case-insensitive and may be abbreviated as long as they remain unique (for example `-Dest`). `GCIE -?` displays a short help text.

| Parameter | Description |
|---|---|
| `-FileIn <file> [<file> ...]` | One or more GameCube disc images, standalone TGC files, RARC archives or N64 ROMs. The parameter name is optional. `-` stands for the paths from standard input (see [Reading paths from standard input](#reading-paths-from-standard-input)). If GCIE is started without any parameters, it prompts for a file. |
| `-Extract <regex>` | Extracts all files whose full path matches the regular expression (case-insensitive). The folder structure of the image is recreated in the output folder. The contents of a TGC file are written to a folder with the name of the TGC file. N64 ROMs receive the extension that is common for their byte order (see [ROM file extensions](#rom-file-extensions)). Accepts a single image or archive only. |
| `-LiteralExtract <path> [<path> ...]` | Extracts the files with exactly these paths in the image, as listed by `-ListFiles` (for example `/tgc/zelda.tgc/zlp_f.n64`). The paths are not interpreted as patterns. Case is ignored, the leading `/` (or `./`) is optional and `\` is accepted as separator. `-` reads the paths from standard input (see [Selecting files with a list](#selecting-files-with-a-list)). Files are extracted in the same way as with `-Extract`. A listed TGC file is extracted as a file, and listed files inside of it are not extracted. Paths that are not found are reported with a warning, together with files of the same name. Accepts a single image or archive only. |
| `-ListFiles <Text\|Json\|JsonLines>` | Lists all files in the image instead of extracting them, including TGC files and their contents. `Text` and `Json` save the list as `FileList.txt` or `FileList.json` in the output folder. `JsonLines` writes one JSON object per file to standard output (see [Processing the output](#processing-the-output)). Accepts a single image or archive only. |
| `-TGCAsFile` | Extracts matching TGC files as files instead of skipping them. Their contents are not extracted. Without this switch, a matching TGC file is skipped and only its contents are matched. TGC files are always read, including nested ones. Only available with `-Extract`. |
| `-Force` | Overwrites existing files. Folders are never overwritten (see [Output folder and existing files](#output-folder-and-existing-files)). |
| `-Destination <folder>` | Output folder for extracted files and file lists. Default: the current folder. The folder is created if it does not exist. |
| `-NoPause` | Exits without waiting for the Enter key. Intended for automation. |
| `-NoUpdate` | Uses only the cached lists of supported ROMs, regardless of their age, and does not contact GitHub. Without cached lists, ROMs are still extracted and hashed, but not assigned to a port. |
| `-UpdateHashes` | Only updates the cached lists of supported ROMs, without processing any files. |
| `-JsonLines` | Writes the verification results as JSON Lines to standard output. |
| `-Verbose` | Displays additional diagnostic messages. |

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Completed without errors. Files skipped because they already exist are not considered errors. |
| 1 | None of the files could be processed. For an image, this means that nothing was written, including the case that no matching file was found. With `-UpdateHashes`: no list is available, neither an updated nor a cached one. |
| 2 | Errors occurred, but at least one file was processed (for example, a single file could not be extracted, a ROM could not be verified or one of several files has an unknown format). With `-UpdateHashes`: the lists could not be updated. The cached lists are retained. |

## Output folder and existing files
Output is written to the current folder, or to the folder specified with `-Destination`. Existing files are skipped with a warning. To overwrite them, specify `-Force`. Folders are never overwritten, not even with `-Force`. If a folder has the same name as an output file, the file is skipped with a warning. A file with the same name as an output folder is replaced with `-Force`. This is the case, for example, when a TGC file that was extracted with `-TGCAsFile` is extracted again without it.

Names that cannot be used in the output folder are changed: `.` and `..` become `_`, and on Windows (or on a drive with FAT, exFAT or NTFS) also characters such as `?` and a dot or space at the end. If two files of an image would then have the same path, the second one receives a number, for example `file (2).bin`. Each changed name is reported.

## ROM file extensions
The N64 community uses the file extension to indicate the byte order of a ROM: `.z64` for big-endian, `.v64` for byte-swapped and `.n64` for word-swapped ROMs. The ROMs on the GameCube discs are big-endian but are named `.n64` there. GCIE therefore saves every extracted ROM with the extension that matches its byte order. ROMs with an unknown byte order keep their extension. Each renamed file is reported with a short note.

## Lists of supported ROMs
The lists of supported ROMs are downloaded from GitHub and cached for one hour in `Hashes.json`. If GitHub is unavailable, the most recently downloaded lists are used. With `-NoUpdate`, GitHub is not contacted. The cache is stored in the user profile:

| System | Cache folder |
|---|---|
| Windows | `%LOCALAPPDATA%\GCIE` |
| Linux | `$XDG_CACHE_HOME/GCIE`, or `~/.cache/GCIE` if `XDG_CACHE_HOME` is not set |
| macOS | `~/Library/Caches/GCIE` |

The environment variable `GCIE_CACHE_DIR` sets a different folder, for example for a portable installation.

## Reading paths from standard input
If `-` is specified as a file, GCIE reads the paths from standard input, one per line. Empty lines are ignored, and quotes around a path are removed. This is useful for processing the results of a file search:
```
find ~/roms -name '*.z64' | ./GCIE -                                # Linux, macOS
dir /b /s C:\roms\*.z64 | GCIE -                                    # Windows Command Prompt
(Get-ChildItem C:\roms -Recurse -Filter *.z64).FullName | ./GCIE -  # PowerShell
GCIE - < list.txt                                                   # Paths from a text file
```
The paths from standard input are processed at the position of `-`, so they can be combined with other files (for example `GCIE game.iso - extra.z64`). Standard input is only read if `-` is specified. To process a file that is named `-`, specify it as `./-` or with its full path.

The paths must be complete, or relative to the current folder. In PowerShell, pass `.FullName` as shown, as Windows PowerShell 5.1 may otherwise pass file names without their folder.

Standard input is read as UTF-8 if it is valid UTF-8, otherwise in the encoding of the console. This covers PowerShell 7, the Windows Command Prompt and Linux and macOS. Two cases require attention on Windows:
- Windows PowerShell 5.1 sends only ASCII characters by default. Paths with other characters, such as umlauts, are not found. Set `$OutputEncoding = [System.Text.UTF8Encoding]::new()` beforehand, or pass the files as arguments.
- Text files with paths should be saved as UTF-8. Files saved as "ANSI" are not read correctly if they contain non-ASCII characters.

## Selecting files with a list
`-LiteralExtract -` reads the paths of the files to extract from standard input. Three formats are accepted, detected by the first character:
- One path per line.
- The output of `-ListFiles JsonLines`, one JSON object per line.
- A file list saved with `-ListFiles Json` (`FileList.json`), also one that was shortened by hand.

From JSON, the property `FullName` is used, or `Path` and `Name` if it is missing, as in `FileList.json`. This makes it possible to select files from a list and extract exactly these:
```
./GCIE game.iso -ListFiles JsonLines | grep thp | ./GCIE game.iso -LiteralExtract -       # Linux, macOS
GCIE game.iso -LiteralExtract - < FileList.json                                           # Windows Command Prompt
./GCIE game.iso -ListFiles JsonLines | Where-Object { $_ -match 'thp' } | ./GCIE game.iso -LiteralExtract -  # PowerShell
```

## Processing the output
With `-ListFiles JsonLines` and `-JsonLines`, standard output contains data only, one JSON object per line. All messages are written to standard error. Non-ASCII characters are escaped (for example `\u30d5`), so that file names are transferred correctly regardless of the console encoding.

Example in PowerShell:
```powershell
$files = ./GCIE game.iso -ListFiles JsonLines | ConvertFrom-Json
$files | Where-Object Size -gt 1MB | Sort-Object Size
```
