<#
.SYNOPSIS
Tests the PowerShell module GCIE and the examples of an unpacked PowerShell archive. Called by Test-Build.ps1.

.DESCRIPTION
Runs in Windows PowerShell 5.1 and in PowerShell 7, so this file must stay compatible with 5.1 and contain only ASCII
characters (5.1 reads files without BOM in the ANSI code page). Prints one PASS/FAIL line per check.
Exit code: 0 if all checks passed, 1 otherwise.
#>
[CmdletBinding()]
param (
    # Unpacked PowerShell archive (contains the folders GCIE and examples)
    [Parameter(Mandatory)] [string] $ArchiveRoot,
    # Folder with test.gcm and standalone.tgc from mkimg.py
    [Parameter(Mandatory)] [string] $ImageFolder,
    # Empty folder for output files
    [Parameter(Mandatory)] [string] $WorkFolder
)

$ErrorActionPreference = 'Stop'
$script:failed = 0
function Assert {
    param([bool] $Condition, [string] $Message)
    if ($Condition) {
        Write-Host "PASS  [$($PSVersionTable.PSVersion.Major)] $Message"
    }
    else {
        Write-Host "FAIL  [$($PSVersionTable.PSVersion.Major)] $Message"
        $script:failed++
    }
}

try {
    # Own cache folder, so the test neither uses nor changes the real cache of the user
    $env:GCIE_CACHE_DIR = Join-Path $WorkFolder 'cache'
    $image = Join-Path $ImageFolder 'test.gcm'
    $examples = Join-Path $ArchiveRoot 'examples'

    Import-Module (Join-Path $ArchiveRoot 'GCIE')
    $module = Get-Module GCIE
    Assert ($module -and $module.ExportedCmdlets.Count -eq 7) "Import-Module: 7 cmdlets, version $($module.Version)"

    # Relative paths are resolved against the PowerShell location, not the working directory of the process
    Push-Location -LiteralPath $ImageFolder
    try {
        $disc = Get-GCImage test.gcm -WarningAction SilentlyContinue
    }
    finally {
        Pop-Location
    }
    Assert ($disc -is [GC.Disc] -and $disc.Header.GameCode.Region -eq 'Europe') 'Get-GCImage with a relative path'

    # The same bytes in the game name: Shift-JIS on Japanese discs, Windows-1252 on all others
    $names = foreach ($code in 'GTSJ', 'GTSE', 'GTSP') {
        $bytes = [byte[]]::new([GC.DiscHeader]::Length)
        [System.Text.Encoding]::ASCII.GetBytes($code).CopyTo($bytes, 0)
        ([byte[]](0x41, 0x20, 0x93, 0xFA, 0xE9)).CopyTo($bytes, 0x20)
        [GC.DiscHeader]::new($bytes).GameName
    }
    Assert ($names[0] -match '^A \u65E5' -and $names[1] -ceq "A $([char]0x201C)$([char]0xFA)$([char]0xE9)" -and $names[2] -ceq $names[1]) 'Game name: encoding by region'
    Assert ($disc.Header.GameName -ceq "T$([char]0xC9)ST DISC") 'Game name with an accent'

    $files = @(Get-GCFile $image -WarningAction SilentlyContinue)
    Assert ($files.Count -eq 11) "Get-GCFile: 11 files ($($files.Count))"
    # Japanese name, written with \u escapes to keep this file ASCII
    Assert (@($files | Where-Object { $_.FullName -match '^/\u30D5\u30A1\u30A4\u30EB/\u65E5\u672C\u8A9E\.txt$' }).Count -eq 1) 'Get-GCFile: Shift-JIS name decoded'
    Assert (@(Get-GCFile $image -Filter '*.n64' -WarningAction SilentlyContinue).Count -eq 3) 'Get-GCFile -Filter: 3 ROMs'

    # Pipeline from Get-ChildItem (binds -LiteralPath by PSPath), also with wildcard characters in the name
    $bracketImage = Join-Path $WorkFolder 'test [!].gcm'
    Copy-Item -LiteralPath $image -Destination $bracketImage
    $fromPipeline = @(Get-ChildItem -LiteralPath $bracketImage | Get-GCFile -WarningAction SilentlyContinue)
    Assert ($fromPipeline.Count -eq 11) 'Get-GCFile from Get-ChildItem, file name with [ ]'
    Assert ((Get-GCImage -LiteralPath $bracketImage -WarningAction SilentlyContinue) -is [GC.Disc]) 'Get-GCImage -LiteralPath with [ ]'

    # Export-GCFile: folder structure, TGC passed in is written as a file
    $out = Join-Path $WorkFolder 'out'
    $written = @(Get-GCFile $image -Filter '*/a.bin' -WarningAction SilentlyContinue | Export-GCFile -Destination $out -PassThru)
    Assert ($written.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $out 'tgc/zelda.tgc/sub/a.bin'))) 'Export-GCFile: folder structure rebuilt'
    $written = @(Get-GCFile $image -Filter '*/deep.tgc' -WarningAction SilentlyContinue | Export-GCFile -Destination $out -PassThru)
    Assert ($written.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $out 'tgc/Nested.TGC/deep.tgc') -PathType Leaf)) 'Export-GCFile: nested TGC written as a file'
    $written = @(Get-GCFile $image -Filter '*/a.bin' -WarningAction SilentlyContinue | Export-GCFile -Destination $out -PassThru -WarningAction SilentlyContinue -WarningVariable warnings)
    Assert ($written.Count -eq 0 -and @($warnings | Where-Object { "$_" -like '*already exists*' }).Count -eq 1) 'Export-GCFile: existing file skipped with a warning'

    # ROMs get the extension of their byte order, reported in the verbose output
    $out2 = Join-Path $WorkFolder 'out2'
    $written = @(Get-GCFile (Join-Path $ImageFolder 'roms.gcm') | Export-GCFile -Destination $out2 -PassThru -Verbose 4>&1)
    $names = @($written | Where-Object { $_ -is [System.IO.FileInfo] } | ForEach-Object Name | Sort-Object)
    Assert (($names -join ',') -eq 'native.z64,swapped.v64,unknown.n64,words.n64') "Export-GCFile: ROM extensions by byte order ($($names -join ', '))"
    Assert (@($written | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] -and $_.Message -like 'Saved *' }).Count -eq 3) 'Export-GCFile: 3 renamed ROMs in the verbose output'

    # Names with "." and "..", in the verbose output like the ROMs.
    $out4 = Join-Path $WorkFolder 'out4'
    $written = @(Get-GCFile (Join-Path $ImageFolder 'paths.gcm') -Filter '/a/*' | Export-GCFile -Destination $out4 -Force -PassThru -Verbose 4>&1)
    $content = @($written | Where-Object { $_ -is [System.IO.FileInfo] } | ForEach-Object { $_.FullName.Substring($out4.Length + 1).Replace('\', '/') + '=' + [System.IO.File]::ReadAllText($_.FullName) })
    Assert (($content -join ',') -ceq 'a/_/b.bin=dot,a/_/b (2).bin=dots,a/b.bin=normal') "Export-GCFile: names that lead to the same file ($($content -join ', '))"
    Assert (@($written | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] -and $_.Message -like 'Saved *' }).Count -eq 2) 'Export-GCFile: changed paths in the verbose output'

    # Paths given to the library by a program are not changed, but must not lead out of the output folder either
    Invoke-Expression 'class TestLog : GCIE.ILog { [void] Info([string] $m) { } [void] Verbose([string] $m) { } [void] Warning([string] $m) { } [void] Error([string] $m) { } }; $log = [TestLog]::new()'
    $exporter = [GC.FileExporter]::new($out4, $true, $log)
    $caught = $null
    try { [void]$exporter.Export(@(Get-GCFile (Join-Path $ImageFolder 'paths.gcm'))[0], '../outside.bin') } catch { $caught = $_.Exception.GetBaseException() } finally { $exporter.Dispose() }
    Assert ($caught -is [System.IO.InvalidDataException] -and !(Test-Path -LiteralPath (Join-Path $WorkFolder 'outside.bin'))) 'FileExporter: path outside of the output folder rejected'

    # Export-GCN64Rom | Test-N64Rom
    $roms = Join-Path $WorkFolder 'roms'
    $results = @(Export-GCN64Rom $image -Destination $roms -WarningAction SilentlyContinue | Test-N64Rom -NoUpdate -WarningAction SilentlyContinue)
    Assert ($results.Count -eq 3 -and @($results | Where-Object { $_ -is [GCIE.RomCheckResult] -and -not $_.ListAvailable }).Count -eq 3) 'Export-GCN64Rom | Test-N64Rom: 3 results'
    $header = Get-N64RomHeader (Join-Path $roms 'TLoZ-OoT-GC-EU.z64')
    Assert ($header.GameCode.ToString() -eq 'NZLP') 'Get-N64RomHeader'

    # Errors are non-terminating: the next file is still processed
    $err = $null
    $ok = @(Get-GCImage (Join-Path $ImageFolder 'missing.iso'), $image -ErrorAction SilentlyContinue -ErrorVariable err -WarningAction SilentlyContinue)
    Assert ($ok.Count -eq 1 -and $err.Count -ge 1) 'Missing file: error, the other file is still read'

    Assert ($null -ne (Get-FormatData -TypeName GC.FileEntry)) 'Format data loaded'

    # Help: every cmdlet has a written synopsis (without a help file, Get-Help only shows the syntax there) and examples
    foreach ($command in $module.ExportedCmdlets.Keys) {
        $help = Get-Help $command
        $exampleCount = @($help.Examples.Example).Count
        Assert ($help.Synopsis -notmatch '^\s*\S+\s+\[' -and $help.Synopsis.Length -gt 10 -and $exampleCount -ge 1) "Get-Help $($command): synopsis and $exampleCount example(s)"
    }

    # Cut off in the middle of the last file
    $cut = Join-Path $WorkFolder 'cut.gcm'
    $imageBytes = [System.IO.File]::ReadAllBytes((Join-Path $ImageFolder 'test.gcm'))
    [System.IO.File]::WriteAllBytes($cut, [byte[]]$imageBytes[0..($imageBytes.Length - 3000)])
    $exportError = $null
    Get-GCFile $cut -Filter '*zelda2e.n64' -WarningAction SilentlyContinue | Export-GCFile -Destination $WorkFolder -Force -ErrorAction SilentlyContinue -ErrorVariable exportError
    Assert ("$exportError" -eq 'Could not extract "/zelda2e.n64". Part of this file is missing from the image.') "Export-GCFile: incomplete file reported ($exportError)"

    $exportError = $null
    $written = @(Export-GCN64Rom $cut -Destination (Join-Path $WorkFolder 'cutRoms') -WarningAction SilentlyContinue -ErrorAction SilentlyContinue -ErrorVariable exportError)
    Assert ($written.Count -eq 2 -and "$exportError" -eq 'Could not extract "/zelda2e.n64". Part of this file is missing from the image.') "Export-GCN64Rom: incomplete ROM reported, the others extracted ($($written.Count))"

    # A size of the file table that is too big: reported as damaged, before memory is reserved for it
    $big = Join-Path $WorkFolder 'big-table.gcm'
    $imageBytes[0x428] = 0xFF
    [System.IO.File]::WriteAllBytes($big, $imageBytes)
    $tableError = $null
    Get-GCImage $big -ErrorAction SilentlyContinue -ErrorVariable tableError
    Assert ("$tableError" -like 'The file table is damaged: its size of * bytes is not possible.') "Get-GCImage: impossible size of the file table ($tableError)"

    # --- Compressed images ---
    $expected = @(Get-GCFile $image -WarningAction SilentlyContinue | ForEach-Object { "$($_.FullName) $($_.FileOffset) $($_.Size)" }) -join ','
    $hash = (Get-FileHash -LiteralPath (Join-Path $roms 'TLoZ-MM-GC-US.z64')).Hash
    foreach ($name in 'test.ciso', 'test.gcz', 'test.rvz') {
        $source = Join-Path $ImageFolder $name
        $files = @(Get-GCFile $source -WarningAction SilentlyContinue)
        $written = @($files | Where-Object Name -EQ 'zelda2e.n64' | Export-GCFile -Destination (Join-Path $WorkFolder $name) -PassThru)
        Assert ((@($files | ForEach-Object { "$($_.FullName) $($_.FileOffset) $($_.Size)" }) -join ',') -ceq $expected -and $files[0].ImagePath -eq $source) "Get-GCFile: $name"
        Assert ($written.Count -eq 1 -and (Get-FileHash -LiteralPath $written[0].FullName).Hash -eq $hash) "Export-GCFile: $name"
        # Without a stream, the library opens the image itself. The file on the disk as stream would give wrong data.
        $file = $files | Where-Object Name -EQ 'zelda2e.n64'
        $target = Join-Path $WorkFolder "$name.z64"
        [void]$file.WriteFile($target)
        $caught = $null
        $stream = [System.IO.File]::OpenRead($source)
        try { [void]$file.WriteFile($stream, $target, $true) } catch { $caught = $_.Exception.GetBaseException() } finally { $stream.Dispose() }
        Assert ((Get-FileHash -LiteralPath $target).Hash -eq $hash -and $caught -is [System.ArgumentException]) "WriteFile: $name"
        Assert ((Get-GCImage $source -WarningAction SilentlyContinue).Header.GameName -ceq $disc.Header.GameName) "Get-GCImage: $name"
    }

    # --- RARC archives with the cmdlets ---
    $expected = @{}
    foreach ($entry in (New-Object GC.RARC (Join-Path $ImageFolder 'plain.arc')).Entries) {
        if (-not $entry.IsDirectory) { $expected[$entry.FullName] = [System.BitConverter]::ToString($entry.GetData()) }
    }
    foreach ($name in 'plain.arc', 'packed.szs', 'packed.szp') {
        $source = Join-Path $ImageFolder $name
        $out3 = Join-Path $WorkFolder "archive-$name"
        $files = @(Get-ChildItem -LiteralPath $source | Get-GCFile)
        $written = @($files | Export-GCFile -Destination $out3 -PassThru)
        $same = @($files | Where-Object {
                [System.BitConverter]::ToString([System.IO.File]::ReadAllBytes((Join-Path $out3 $_.FullName.TrimStart('/')))) -ceq $expected[$_.FullName]
            })
        Assert ($files.Count -eq 4 -and $written.Count -eq 4 -and $same.Count -eq 4 -and $files[0].ImagePath -eq $source) "Get-GCFile | Export-GCFile: $name"
    }
    Assert (@(Get-GCFile (Join-Path $ImageFolder 'packed.szs') -Filter '/sub/*').Count -eq 2) 'Get-GCFile -Filter with an archive'
    # Files of images and archives in one pipeline
    $written = @(Get-GCFile $image, (Join-Path $ImageFolder 'packed.szs') -Filter '*t*.*' -WarningAction SilentlyContinue | Export-GCFile -Destination (Join-Path $WorkFolder 'mixed') -PassThru)
    Assert (@($written | Where-Object Name -EQ 'text.txt').Count -eq 1 -and $written.Count -gt 1) "Export-GCFile: image and archive together ($($written.Count) files)"
    Assert ((Get-GCFile (Join-Path $ImageFolder 'packed.szs') -Filter '/text.txt' | ConvertTo-Json -Depth 3 -Compress).Length -lt 2000) 'Get-GCFile: archive data is not part of the object'
    $damaged = Join-Path $WorkFolder 'damaged.szs'
    [System.IO.File]::WriteAllBytes($damaged, [byte[]][System.IO.File]::ReadAllBytes((Join-Path $ImageFolder 'packed.szs'))[0..200])
    $archiveError = $null
    $files = @(Get-GCFile $damaged, (Join-Path $ImageFolder 'plain.arc') -ErrorAction SilentlyContinue -ErrorVariable archiveError)
    Assert ($files.Count -eq 4 -and "$archiveError" -like 'Could not read the archive "damaged.szs". *') "Get-GCFile: damaged archive reported ($archiveError)"
    $archiveError = $null
    Get-GCImage (Join-Path $ImageFolder 'plain.arc') -ErrorAction SilentlyContinue -ErrorVariable archiveError
    Export-GCN64Rom (Join-Path $ImageFolder 'packed.szs') -Destination $WorkFolder -ErrorAction SilentlyContinue -ErrorVariable +archiveError
    Assert (@($archiveError | Where-Object { "$_" -like '*is a RARC archive. Use Get-GCFile*' }).Count -eq 2) "Get-GCImage, Export-GCN64Rom: archives are not images"

    # --- RARC archives, Yaz0 and Yay0 (classes of the library) ---
    $plain = New-Object GC.RARC (Join-Path $ImageFolder 'plain.arc')
    $packed = New-Object GC.RARC (Join-Path $ImageFolder 'packed.szs')
    $names = '/text.txt,/sub/,/sub/deeper/,/sub/deeper/' + [string][char]0x65E5 + [char]0x672C + [char]0x8A9E + '.bin,/sub/packed.bin,/empty/,/nothing.bin'
    Assert (($plain.Entries.FullName -join ',') -ceq $names -and $plain.RootName -eq 'archive' -and $plain.Entries[3].ParentIndex -eq 2) "RARC: files and folders"
    $packedOld = New-Object GC.RARC (Join-Path $ImageFolder 'packed.szp')
    $text = 'Text that is repeated. ' * 20 + [string][char]0 * 1000 + 'end'
    foreach ($case in @{ Name = 'not compressed'; Archive = $plain }, @{ Name = 'Yaz0'; Archive = $packed }, @{ Name = 'Yay0'; Archive = $packedOld }) {
        $entries = $case.Archive.Entries
        Assert (($entries.FullName -join ',') -ceq $names -and [System.Text.Encoding]::ASCII.GetString($entries[0].GetData()) -ceq $text -and $entries[6].GetData().Length -eq 0) "RARC: content of the files ($($case.Name))"
    }
    Assert (-not $plain.IsCompressed -and $packed.IsCompressed -and $packedOld.IsCompressed) 'RARC: compression recognized'
    Assert ([System.Text.Encoding]::ASCII.GetString([GC.Yaz0]::Decompress($plain.Entries[4].GetData())) -ceq $text -and "$($plain.Entries[4].Attributes)" -match 'Yaz0') 'RARC: file that is compressed on its own'
    # Damaged data has to be reported as such, whatever is wrong with it
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $ImageFolder 'packed.szs'))
    $old = [System.IO.File]::ReadAllBytes((Join-Path $ImageFolder 'packed.szp'))
    $whole = [System.IO.File]::ReadAllBytes((Join-Path $ImageFolder 'plain.arc'))
    Assert ([GC.RARC]::IsRARC($whole) -and [GC.RARC]::IsRARC($bytes) -and [GC.RARC]::IsRARC($old) -and -not [GC.RARC]::IsRARC([byte[]](1..100))) 'RARC: archives recognized by their content'
    $loop = $whole.Clone()
    for ($i = 0; $i -lt $loop.Length - 20; $i += 4) {
        # The entry of the folder "sub" (the first one with the attribute 2) points to the top folder instead
        if ($loop[$i] -eq 0xFF -and $loop[$i + 1] -eq 0xFF -and $loop[$i + 4] -eq 2) { $loop[$i + 11] = 0; break }
    }
    $size = $bytes.Clone()
    $size[4] = 0xFF
    foreach ($case in @{ Name = 'truncated Yaz0'; Data = $bytes[0..200] }, @{ Name = 'truncated Yay0'; Data = $old[0..($old.Length - 20)] },
        @{ Name = 'wrong size of Yaz0'; Data = $size },
        @{ Name = 'truncated RARC'; Data = $whole[0..100] }, @{ Name = 'folder that contains itself'; Data = $loop }, @{ Name = 'no RARC'; Data = [byte[]](1..100) }) {
        $caught = $null
        try { [void](New-Object GC.RARC (, [byte[]]$case.Data)) } catch { $caught = $_.Exception.GetBaseException() }
        Assert ($caught -is [System.IO.IOException] -or $caught -is [System.IO.InvalidDataException]) "RARC: $($case.Name) is reported ($($caught.Message))"
    }

    # --- Error messages ---
    $wrapped = New-Object System.InvalidOperationException 'outer', (New-Object System.OutOfMemoryException)
    Assert ([GCIE.Errors]::GetInnerMessage($wrapped) -ceq 'Out of memory.') 'Errors: out of memory'

    # --- Zstandard (used by RVZ images) ---
    # Made with the official library. Together they use every kind of block, literals and tables of the format.
    $vectors = @(
        @{ Size = 3813; Hash = 'FDE0BAB5D12A80E5C8B781426889C4E3F86631298711270ABBFFA889A9DCB991'; Data = 'KLUv/QBYRAAACO0BABaonBBaZgB+AQAA' }
        @{ Size = 54; Hash = '4C01B4B67FA1312AB306E7E82EF86AE9A15BEC214FF85BDD674F14C983AB8B49'; Data = 'KLUv/SQ2rQAAYkMEBuAPAEp4efuNr79q73qDfRQA2jT0rg==' }
        @{ Size = 2108; Hash = 'FE8BFAF8CCA319DCBB4477E659AD7CB254A93766E62F940067A3DD5128DCE405'; Data = 'KLUv/QAQbQAAGAl+dgNUAQAtmwVMCg==' }
        @{ Size = 1150; Hash = 'ED314937CA3D7E2FFEB9220FCD3A83BCEF41A4AFA8C8A1CA2FA56653162EBB5A'; Data = 'KLUv/QAAvAcAxAMpdXV1KXV1dSl1dSl1dSl1dXUpdXV1KSl1dXV1dXV1KXUpKXV1dXV1dXV1dXV1dXV1dSl1KXV1dXV1dXVcqDCzDjACYoixvAERQBAGKeioU2Wh1oYW7cObpkvynZdn7M/ek7+e9VtHDOZUhMKIi2QIf0uvS/QGAgs7hvQ5Te45CZ+EqAtBucvISGKCGVmA9jqLDz0uVnJ4wEvUQp4qXrKYI3BnTLhiiSeaXZhBBUfpAxL3B2GEDMRPIVq9sUc+0jHaZPRTdWgPwO+Nken41imWf4cOKcA/8RRcfvK2jPP2PKl6+FlEA9rTlEN4mAtCBwRz4ZPW+TUBAGB1dXV1KSkpKXV1KXUL/J5JdAjMrrko1HgDhhOhWxF9WtZDL3IE' }
        @{ Size = 8; Hash = '0EE43CBF8616577E6FC56787328338510D8036C8EC7B6A3C71736C15922A6666'; Data = 'KLUv/SAIHQAAQYkA' }
        @{ Size = 131071; Hash = '667AF27BA601C75C75DFDB1004BB3DA61DCCABBE0CEA4C3CB02427D880F75B63'; Data = 'KLUv/aD//wEATQAACAABAPv/5E4I' }
        @{ Size = 7255; Hash = '08F7522CAA9ECF91B27E56650B719FE37E5AC6106AA0ADE4AA13CBE76E18D0A8'; Data = 'KLUv/UAQVxtEAAAIAAEA/Md3QrtiAAA=' }
        @{ Size = 192658; Hash = '434C9B6A2F5F3E177BAC60325C61CCECD3CC0E9A80C61F9EB0BBCA37C58483FE'; Data = 'KLUv/YA4kvACAEwAAAgAAQD8/zkQApOEBwA=' }
        @{ Size = 1061; Hash = '361314769D7274726EB1307E8C759106E0BB4AB74FD0629994EA2919F1C7077F'; Data = 'KLUv/WAlA8UGALKBAgXgDyYgJYAGaw+AiajAJe0GQMpQ2XkQGMKgs0ljzDZSI7b4I8iV4AL13Swx05iq8L/KmsE7c6INgCL1QbmfXgTxL58F6QA9fLTAk9xOVxPf8r4n0eg2xj2xE2pwZO220SZ0lFRJjoYY1yAN0MEtsz2BFcEsPBbgc3KzYrUS1ZWGbBntYEHxKMvFa+f9jWWw5FinUuB9m3HfnJnhiIjwgqAxeqhLCDeEZXYEcPy9e8BU130HsUgJcg08b3Zg11xGdO/rDGdclfZq11P9qbjWaGvXpL0gBQ==' }
        @{ Size = 4988; Hash = '11F2E05BDF84A6D3D02AE86F51C4AEFACD93841511612A29E75BA530D02BEF75'; Data = 'KLUv/QAAtAQARlQOBuAPACRnAwsACwALAEGCoSHAm2ZQELACGQRGaBFoYQtiLANggyMtgEyK4ytYAmVnaIdRSCIcgUYDIiCQJprAsAf0fQAYNdYUQyBRJqEUrF2DS+14i+Za9GLQEmBM9fsHeLTdTLNdkRywJzf97DbrhBzQ7Jd6XTiuZi6jw/Q1IZBaXMOlbhAZnzw+WWO5Ysk5NScDxAQAx5AKCQAJAAkAiSKsYdBip+AKZJGGAZglKBUIBkytOLYOG0YLJmlyQRpUE9EMJiAgAiMgiCl6QgjQmZ8WLvC9BroE+JCxcN17Z4ebJvc2+tR0cAcZhAhX3bOwyV0hlwaSNQ9D+FUOczLLxhcquLeeD41QBg/bpT/2OcIP61oSa6NnmlXLJtpnHELl2t56raiLXI6kv26TiQXkBADXkAoJAAkACQCQNGAk2xTFAR9hGWJMDIU7Mx1iFjjKEQUbwRAPBaYKRIgowAIpKCCEGERO0QMRfEOQQwwxa25uO6Mx4wfaKOQHSLDyvgN+usfjQ4NmOp8jV6syRl83efC0JFlVhYn3UmW3Kc/N495g0YmWAChL3dAvTYeOPU0A/1dryoA0fiyCIWJZFHBYkK+zNASbQo4ftoNdYS90BABTTgdJuulI4QkReg5OyEoNcel1MbmIDA0kcQ3w2/IoLCowhhuaLnnhxnWbua82k6LJ8IzkIiiKdjtOV+4zz0VAx+BkQHb1r2DYg9xzny+2h0Jp7JExRvq+Iwcbp7XOkQPsfpawLbYhnYlNyhdsb8yu1kSpv44lCNYLN2U9ZPBoAiB10eIhZLAOuIbf9yhB9QMAc8kEAQNak4/CG2BPBIEkcslwofM3uSg4EfwMEiEBw+bGxgNgmMIVsmw0QO8/wuI21ZpUaAgGZelJkKEbBiQAez2kAHeWRtuHHiSjJMCdoFcHXotTQ2Ecg9mtlJ184AXINMd96GoqqnNcUuB2zb7+sAuaRx8j72aKQEXAQbIj' }
        @{ Size = 1063; Hash = '78B1F108B523A26E7AB972300F3FF72428871EE5B451C0032B128F18CA65119E'; Data = 'KLUv/QAInQ8ASkF8BxDg6YAHQjnVs5OD6qMpBEoHcQByAHIARPNxluCooGk55EBr/aB5nlq6702sU3gmBqP8jav0in2W9e+y7Rqw4/V9nE1QEgBO2docQT7FudcxqZ29ztTc93lhct/1CpMdTbarIKbslbUgSUf005eC8G6RXg7BS2bsxNoGH9XThhvfcZGV5f6fEgUNN7gF7QMS/QKK8Tk0PyD4B5mi9/fDV3n8aeY4sDSkJV6gKWmbBIDWgvWQQDGLcfMjpcnnFrfnuL71t+3ZoGyiMV45Gpo4w+wwLJ4TH9D2PPCUJdmV6q53Z/s1x+jMW4ST/GDx86t3LOYLQSSfFjmeZVEDXNadDVGJCk78y8ECVk287kVPRvQ8fb+DVDeYS8Oguy8289T906s5HH4UWpr/zpse8WGYjScOoMQq6NlOefikg67EnRuYrc++r+Tb9Dtp6ueiux9SaxIzXiRb4hV2xxNW2PbpK5EexCZfGyrc4sQnKQOtKQcAl3sT8uczs4R7hQnlAu9iTGQiXo8ooFGk0/E73sTI1JivehBDL9iXVdEqy5K8teWZD1+qcEdqYjjUzcN5y/K4HCHrP+WXHTxd2qwSvsu/Y/32f8g980CJmXfk/PcAvqcLFoqYpms0aMkUkL/Od85oBADmpYlEEPewzKslDitIAw==' }
    )
    $decoder = New-Object GC.ZstandardDecoder
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $right = 0
    $reported = 0
    foreach ($vector in $vectors) {
        $data = [System.Convert]::FromBase64String($vector.Data)
        $target = New-Object byte[] $vector.Size
        $size = $decoder.Decompress($data, $data.Length, $target, $target.Length)
        if ($size -eq $vector.Size -and [System.BitConverter]::ToString($sha256.ComputeHash($target)).Replace('-', '') -eq $vector.Hash) { $right++ }
        # Truncated: 5 bytes less, so more than an optional checksum is missing
        try { [void]$decoder.Decompress($data, $data.Length - 5, $target, $target.Length) }
        catch { if ($_.Exception.GetBaseException() -is [System.IO.InvalidDataException]) { $reported++ } }
    }
    Assert ($right -eq $vectors.Count) "Zstandard: $right of $($vectors.Count) examples decompressed"
    Assert ($reported -eq $vectors.Count) "Zstandard: $reported of $($vectors.Count) truncated examples reported"

    # --- Json (own reader and writer, no .NET package) ---
    # Only ASCII and \u escapes: a quote, backslash, line break, control character, umlaut, kanji and an emoji (surrogate pair)
    $json = '{"text":"\"\\\/\n\u0001\u00E4\u65E5\uD83D\uDE00","n":[0,-12,9223372036854775807,1.5,-2.5e-3],"b":[true,false,null],"e":[{},[],""]}'
    $value = [GCIE.Json]::Parse($json)
    $expected = $json | ConvertFrom-Json
    $sameNumbers = @(0..4 | Where-Object { [double]$value['n'][$_] -ne [double]$expected.n[$_] }).Count -eq 0
    Assert ($value['text'] -ceq $expected.text -and $value['n'].Count -eq 5 -and $sameNumbers -and $value['n'][2] -eq [long]::MaxValue) 'Json: reads the same as ConvertFrom-Json'
    Assert ($value['b'][0] -eq $true -and $value['b'][1] -eq $false -and $null -eq $value['b'][2] -and $value['e'].Count -eq 3 -and $value['TEXT'] -ceq $value['text']) 'Json: literals, empty values, keys ignore case'
    foreach ($indent in $true, $false) {
        foreach ($asciiOnly in $true, $false) {
            $written = [GCIE.Json]::Serialize($value, $indent, $asciiOnly)
            $again = [GCIE.Json]::Serialize([GCIE.Json]::Parse($written), $indent, $asciiOnly)
            $isAscii = $written -notmatch '[^\x00-\x7F]'
            Assert ($written -ceq $again -and ($written | ConvertFrom-Json).text -ceq $expected.text -and $isAscii -eq $asciiOnly) "Json: written and read again (indent: $indent, ASCII only: $asciiOnly)"
        }
    }
    Assert ([GCIE.Json]::Parse([string][char]0xFEFF + '{"a":1}')['a'] -eq 1) 'Json: BOM at the start'
    $accepted = @('', ' ', '{', '[', '[1', '[1,]', '[,1]', '[1 2]', '{"a"}', '{"a":}', '{"a":1,}', '{a:1}', "{'a':1}", '"abc', '"\x"', '"\u12G4"', '"\u12', 'tru', 'True', 'nul', '-', '+1', '.5', '1e', '1.2.3', '[1]]', '1 2', '// c' |
        Where-Object {
            try { [void][GCIE.Json]::Parse($_); $true }
            catch { $_.Exception.InnerException -isnot [System.FormatException] }
        })
    Assert ($accepted.Count -eq 0) "Json: invalid text is rejected ($($accepted -join ' | '))"
    # Far more levels than the stack could hold: must be an error, not a crash
    $message = $null
    try { [void][GCIE.Json]::Parse('[' * 200000) } catch { $message = $_.Exception.InnerException.Message }
    Assert ($message -like '*nested too deeply*' -and $null -ne [GCIE.Json]::Parse(('[' * 100) + (']' * 100))) 'Json: limit for nested values'

    # --- Examples ---
    $r = @(& (Join-Path $examples 'Export-Roms.ps1') $image -Destination (Join-Path $WorkFolder 'ex-roms') -NoUpdate -WarningAction SilentlyContinue)
    Assert ($r.Count -eq 3) 'Example Export-Roms.ps1'
    $r = @(& (Join-Path $examples 'Find-Files.ps1') $image -Filter '*.n64' -MinSize 1000 -WarningAction SilentlyContinue)
    Assert ($r.Count -eq 3 -and $r[0].Image -eq 'test.gcm') 'Example Find-Files.ps1'
    $csv = Join-Path $WorkFolder 'files.csv'
    & (Join-Path $examples 'Export-FileList.ps1') $image $csv -WarningAction SilentlyContinue
    Assert (@(Import-Csv -LiteralPath $csv).Count -eq 11) 'Example Export-FileList.ps1'
    $r = @(& (Join-Path $examples 'Test-RomFolder.ps1') $roms -NoUpdate -WarningAction SilentlyContinue)
    Assert ($r.Count -eq 3 -and @($r | Where-Object Supported).Count -eq 0) 'Example Test-RomFolder.ps1'
}
catch {
    Write-Host "FAIL  [$($PSVersionTable.PSVersion.Major)] Unexpected error: $($_.Exception.Message)"
    $script:failed++
}

if ($script:failed) {
    exit 1
}
exit 0
