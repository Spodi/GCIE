---
document type: cmdlet
external help file: GCIE.Core.dll-Help.xml
HelpUri: ''
Locale: en-US
Module Name: GCIE
ms.date: 12/15/2026
PlatyPS schema version: 2024-05-01
title: Get-GCFile
---

# Get-GCFile

## SYNOPSIS

Lists the files of a GameCube disc image, a standalone TGC file or a RARC archive.

## SYNTAX

### Path (Default)

```
Get-GCFile [-Path] <string[]> [[-Filter] <string>] [<CommonParameters>]
```

### LiteralPath

```
Get-GCFile [[-Filter] <string>] -LiteralPath <string[]> [<CommonParameters>]
```

## ALIASES

This cmdlet has no aliases.

## DESCRIPTION

Returns one object per file in the file system of a GameCube disc image (ISO/GCM, CISO, GCZ, RVZ) or a standalone TGC file. TGC files are returned as entries of their own, and their contents are returned as well, also of nested TGC files. Folders are not returned.

A RARC archive (usually .arc, .szs or .szp, also compressed with Yaz0 or Yay0) can be read as well. The offsets of its files refer to the decompressed archive. Archives inside of an image are treated as normal files, so they have to be extracted first.

Each object contains the full path in the image (FullName), the offset in the image (FileOffset) and the size. For compressed images (CISO, GCZ, RVZ) the offset refers to the uncompressed image. The objects can be passed to Export-GCFile.

## EXAMPLES

### Example 1: List all files

```powershell
Get-GCFile game.iso
```

Lists all files of the image, including TGC files and their contents.

### Example 2: Find all videos

```powershell
Get-GCFile game.iso -Filter '*.thp'
```

Returns all files whose full path ends with .thp.

### Example 3: Find large files in several images

```powershell
Get-ChildItem *.iso | Get-GCFile | Where-Object Size -gt 10MB | Sort-Object Size -Descending
```

Searches all images in the current folder for files larger than 10 MB.

### Example 4: Extract the files of an archive

```powershell
Get-GCFile mario.szs | Export-GCFile -Destination mario
```

Extracts all files of a RARC archive to the folder mario.

## PARAMETERS

### -Filter

A wildcard pattern for the full path in the image, for example `*.thp` or `/tgc/*`. Case is ignored. `*` also matches `/`, so `*.thp` finds files in all folders.

```yaml
Type: System.String
DefaultValue: ''
SupportsWildcards: true
Aliases: []
ParameterSets:
- Name: (All)
  Position: 1
  IsRequired: false
  ValueFromPipeline: false
  ValueFromPipelineByPropertyName: false
  ValueFromRemainingArguments: false
DontShow: false
AcceptedValues: []
HelpMessage: ''
```

### -LiteralPath

Like -Path, but wildcard characters such as `[` and `]` are taken literally. Files piped from Get-ChildItem are bound to this parameter.

```yaml
Type: System.String[]
DefaultValue: ''
SupportsWildcards: false
Aliases:
- PSPath
- LP
- FullName
ParameterSets:
- Name: LiteralPath
  Position: Named
  IsRequired: true
  ValueFromPipeline: false
  ValueFromPipelineByPropertyName: true
  ValueFromRemainingArguments: false
DontShow: false
AcceptedValues: []
HelpMessage: ''
```

### -Path

One or more GameCube disc images (ISO/GCM, CISO, GCZ, RVZ), standalone TGC files or RARC archives. Wildcards are allowed. Relative paths are resolved against the current PowerShell location.

```yaml
Type: System.String[]
DefaultValue: ''
SupportsWildcards: true
Aliases: []
ParameterSets:
- Name: Path
  Position: 0
  IsRequired: true
  ValueFromPipeline: true
  ValueFromPipelineByPropertyName: false
  ValueFromRemainingArguments: false
DontShow: false
AcceptedValues: []
HelpMessage: ''
```

### CommonParameters

This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable,
-InformationAction, -InformationVariable, -OutBuffer, -OutVariable, -PipelineVariable,
-ProgressAction, -Verbose, -WarningAction, and -WarningVariable. For more information, see
[about_CommonParameters](https://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

### System.String[]

Paths to images, TGC files or RARC archives.

### System.IO.FileInfo

Files from Get-ChildItem.

## OUTPUTS

### GC.FileEntry

One object per file. TGC files that could be read are GC.TGC objects, which are file entries as well.

## NOTES

Part of GCIE, the GameCube Image Extractor: https://github.com/Spodi/GCIE

## RELATED LINKS

- [Export-GCFile](Export-GCFile.md)
- [Get-GCImage](Get-GCImage.md)
