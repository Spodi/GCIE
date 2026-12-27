# GameCube Image Extractor Script for PowerShell
## DESCRIPTION
Extracts or lists files from an uncompressed GameCube image (uncompressed gcm/iso). As this was originally written for "Harbor Masters 64" ports, it tries to extract a supported OoT, MQ or MM ROM by default. But it can also be used to extract any raw file from the gcm/iso by name or just list its file system.

Requires you to install .NET and Powershell on MacOS and Linux (untested, but should work).

> [!TIP]
> Instead of starting the script the usual way, you can also Drag & Drop your rom on the included batch file to kickstart the automatic extraction.

There is also a C# port of this ported by xoascf (aka Amaro): https://github.com/xoascf/GCIE

## KNOWN ISSUES
This version is no longer developed. The following issues are fixed in the [powershell_2026](https://github.com/Spodi/GCIE/tree/powershell_2026) branch and in the C# version ([releases](https://github.com/Spodi/GCIE/releases) starting with `cs-`). Both were made with the help of AI, this version was not. Only this list of issues was put together with AI.

- **ROM check:** If several ROMs are checked at once, an unsupported ROM can show the `HM_Game` of a previous one. It is only supported if `HM_Type` is set, too.
- **ROM check:** With current Windows updates, Windows PowerShell 5.1 shows a security warning for each download of the hash lists. If you decline, ROMs can't be matched to a port.
- **ROM check:** The hash lists can't be updated in PowerShell 7.
- **Damaged images:** Files from an incomplete image are written without an error, but are damaged. Compare the SHA1 of the ROM.
- **Damaged images:** A single unreadable .tgc file stops the extraction of the whole image.
- **-Extract:** All files are written to the folder of the script. Existing files and files with the same name are overwritten without a warning.
- **-Extract:** .tgc files can't be extracted as files, only their contents.
- **-Extract, -ListFiles:** Files that come after a subfolder are listed in the wrong folder.

## PARAMETER
### -fileIn <String\>
**[MANDATORY]**\
GameCube image file to extract or list files from (uncompressed gcm/iso).

### -Extract <String\>
Extracts all files where their full name (path + name) matches this Regular Expression.

### -ListFiles <"Object", "Text", "Json"\>
Lists all files in the image. "Object" sends the file infos as objects to the pipeline. "Text" and "Json" saves the infos as "FileList.txt" or "FileList.json".


## SYNTAX
```
C:\Users\Spodi\Documents\GitHub\GCIE-PS\GCIE-PS.ps1 [-fileIn] <String>
C:\Users\Spodi\Documents\GitHub\GCIE-PS\GCIE-PS.ps1 [-fileIn] <String> [-ListFiles] <String>
C:\Users\Spodi\Documents\GitHub\GCIE-PS\GCIE-PS.ps1 [-fileIn] <String> [-Extract] <String>
```
