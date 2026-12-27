<#
.SYNOPSIS
Starts the GCIE web app on this computer and opens it in the browser. Only reachable from this computer.

.DESCRIPTION
A browser doesn't start .NET from a file opened by double click, so the page needs a web server. This one only serves the
files of one folder. Build the web app first:
dotnet publish src/GCIE.Web -c Release -o dist/web
Works in Windows PowerShell 5.1 and PowerShell 7. End it with Ctrl+C.
#>
[CmdletBinding()]
param (
    # Folder with index.html
    [string] $Path = (Join-Path $PSScriptRoot '../../dist/web/wwwroot'),
    [int] $Port = 8642,
    # Don't open the browser
    [switch] $NoBrowser
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Path).ProviderPath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
$types = @{
    '.html' = 'text/html; charset=utf-8'
    '.js'   = 'text/javascript; charset=utf-8'
    '.wasm' = 'application/wasm'
    '.json' = 'application/json'
    '.txt'  = 'text/plain; charset=utf-8'
}

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
try {
    Write-Host "GCIE is running at http://localhost:$Port/ - press Ctrl+C to stop."
    if (-not $NoBrowser) {
        Start-Process "http://localhost:$Port/"
    }
    while ($listener.IsListening) {
        # Waiting in short steps, so Ctrl+C works
        $task = $listener.GetContextAsync()
        while (-not $task.AsyncWaitHandle.WaitOne(200)) { }
        $context = $task.GetAwaiter().GetResult()
        $response = $context.Response
        try {
            $path = [System.Uri]::UnescapeDataString($context.Request.Url.AbsolutePath).TrimStart('/')
            if (-not $path) { $path = 'index.html' }
            $file = [System.IO.Path]::GetFullPath((Join-Path $root $path))
            if ($file.StartsWith($root, [System.StringComparison]::Ordinal) -and [System.IO.File]::Exists($file)) {
                $bytes = [System.IO.File]::ReadAllBytes($file)
                $type = $types[[System.IO.Path]::GetExtension($file)]
                $response.ContentType = if ($type) { $type } else { 'application/octet-stream' }
                $response.Headers.Add('Cache-Control', 'no-cache')
                $response.ContentLength64 = $bytes.Length
                $response.OutputStream.Write($bytes, 0, $bytes.Length)
            }
            else {
                $response.StatusCode = 404
            }
        }
        catch {
            # E.g. the browser closed the connection. The next request is handled anyway.
            Write-Verbose $_.Exception.Message
        }
        finally {
            try { $response.Close() } catch { Write-Verbose $_.Exception.Message }
        }
    }
}
finally {
    $listener.Close()
}
