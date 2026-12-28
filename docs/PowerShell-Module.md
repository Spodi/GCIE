# PowerShell module
[Back to the README](../README.md)

The PowerShell archive contains the module `GCIE` for Windows PowerShell 5.1 and PowerShell 7 on all platforms. It provides the functions of the program as cmdlets that return objects, for use in scripts and pipelines.

## Importing the module
To use it, import the folder `GCIE` from the archive, or copy it into one of the folders listed in `$env:PSModulePath` and import it by name:
```powershell
Import-Module ./GCIE
```

## Cmdlets
| Cmdlet | Description |
|---|---|
| `Get-GCImage` | Reads a disc image or TGC file: header and file system. |
| `Get-GCFile` | Lists the files of an image, including TGC files and their contents, or of a RARC archive. `-Filter` takes a wildcard pattern for the full path. |
| `Export-GCFile` | Extracts files from `Get-GCFile`, with the folder structure of the image. A TGC file that is passed in is written as a file. |
| `Export-GCN64Rom` | Extracts the N64 ROMs contained in GameCube releases and names them by game and region, like the default extraction of GCIE. |
| `Get-N64RomHeader` | Reads the header of an N64 ROM. |
| `Test-N64Rom` | Verifies N64 ROMs against the lists of supported ROMs. |
| `Update-N64RomList` | Updates the cached lists of supported ROMs. |

Paths are resolved relative to the current PowerShell location. The cmdlets accept files from the pipeline, for example from `Get-ChildItem`. `Get-Help` shows a description and examples for every cmdlet (for example `Get-Help Get-GCFile -Full`). The same help is available in the folder [docs/GCIE](GCIE).

Extracted ROMs receive the [extension that is common for their byte order](Command-Line.md#rom-file-extensions).

## Examples
```powershell
Get-GCFile game.iso -Filter '*.thp' | Export-GCFile -Destination videos
Export-GCN64Rom game.iso -Destination roms | Test-N64Rom
Get-ChildItem *.iso | Get-GCFile | Where-Object Size -gt 10MB
Get-GCFile mario.szs | Export-GCFile -Destination mario
```
The folder [examples](../examples) in the archive contains complete scripts: extracting and verifying ROMs (`Export-Roms.ps1`), searching several images (`Find-Files.ps1`), saving the file list as CSV (`Export-FileList.ps1`) and verifying all ROMs in a folder (`Test-RomFolder.ps1`).

## Using the classes
The classes on which the cmdlets are based (for example `[GC.Disc]` and `[N64.RomHeader]`) can also be used directly. Note that .NET methods resolve relative paths against the working directory of the process, not against the current PowerShell location, so pass full paths there.

The library of the module, `GCIE.Core.dll`, can also be used in other .NET programs (see [Using GCIE.Core in .NET projects](Library.md)).
