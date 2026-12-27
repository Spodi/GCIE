# GameCube Image Extractor Script for PowerShell
## DESCRIPTION
Extracts or lists files from an uncompressed GameCube image (gcm/iso) or a standalone .tgc file. As this was originally written for Harbour Masters ports, it tries to extract a supported OoT, MQ or MM ROM by default. But it can also be used to extract any raw file from the image by name or just list its file system.

The format is detected by the content of the file. The file extension doesn't matter. Compressed images (GCZ, CISO, WIA, RVZ) are not supported. Convert them to ISO with Dolphin first.

Extracted files and file lists are written to the current folder, or to the folder given with -Destination. Existing files are never overwritten unless -Force is used (a warning is shown and the file is skipped).

The automatic extraction also checks the extracted ROMs against the lists of supported ROMs of the Harbour Masters ports (Ship of Harkinian and 2 Ship 2 Harkinian). The lists are downloaded from GitHub and kept for an hour. If GitHub can't be reached, the last downloaded lists are used. With -NoUpdate only the last downloaded lists are used, without asking GitHub.

Works with Windows PowerShell 5.1 and PowerShell 7. On macOS and Linux install PowerShell 7. It already includes .NET.

> [!TIP]
> On Windows you can also drag and drop your image onto the included batch file instead of starting the script the usual way. This starts the automatic extraction.

There is also a C# port of an older version of this script by xoascf (aka Amaro). It is outdated and doesn't include the newer features and fixes: https://github.com/xoascf/GCIE

Exit codes:
- 0: no errors. Files that are skipped because they already exist are not an error.
- 1: fatal error, nothing could be written (no file and no file list). This includes "nothing found to extract".
- 2: an error occurred, but the script went on and wrote at least one file (e.g. one file could not be extracted or a ROM could not be checked).

## DOWNLOAD
[Download this branch as a ZIP file](https://github.com/Spodi/GCIE/archive/refs/heads/powershell_2026.zip) and extract it completely, as the script needs the other files in the folder. There are no separate releases of this version.

The actively developed C# version is available on the [releases page](https://github.com/Spodi/GCIE/releases) and as a [web app](https://spodi.github.io/GCIE/).

## PARAMETER
### -FileIn <String\>
**[MANDATORY]**\
GameCube image (uncompressed gcm/iso) or standalone .tgc file to extract or list files from.

### -Extract <String\>
Extracts all files where their full name (path + name) matches this regular expression. The folder structure of the image is rebuilt in the output folder (see -Destination).

### -ListFiles <"Object", "Text", "Json"\>
Lists all files in the image. "Object" sends the file information as objects to the pipeline. "Text" and "Json" save the file information as "FileList.txt" or "FileList.json" in the output folder (see -Destination).

### -TGCAsFile
Extracts matching .tgc files as files instead of skipping them. Their contents are not extracted. Without this switch, a matching .tgc is skipped and only its contents are matched on their own. TGC files are always read like folders, also nested ones.

### -Force
Overwrites existing files instead of skipping them.

### -Destination <String\>
Folder for the extracted files and file lists. Default: the current folder. It is created if it doesn't exist.

### -NoPause
Does not pause at the end to keep the console open (useful for automation).

### -NoUpdate
Doesn't update the lists of supported ROMs from GitHub, only uses the last downloaded ones, no matter how old they are. Without a downloaded list the ROMs are still extracted, but not matched to a port.

## SYNTAX
```
.\GCIE-PS.ps1 [-FileIn] <String> [-NoPause] [-NoUpdate] [-Force] [-Destination <String>]
.\GCIE-PS.ps1 [-FileIn] <String> [-ListFiles] <String> [-Force] [-Destination <String>]
.\GCIE-PS.ps1 [-FileIn] <String> [-Extract] <String> [-NoPause] [-NoUpdate] [-TGCAsFile] [-Force] [-Destination <String>]
```

## AI DISCLOSURE
- [powershell_2025](https://github.com/Spodi/GCIE/tree/powershell_2025) and older branches: written by Spodi without the use of AI.
- **powershell_2026** (this branch): based on powershell_2025, revised and extended with the assistance of AI (Claude).
- [C# version](https://github.com/Spodi/GCIE): developed with AI (Claude) as a port of this branch.

For code created without any AI involvement, use the branch powershell_2025.
