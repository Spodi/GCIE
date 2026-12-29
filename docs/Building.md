# Building from source
[Back to the README](../README.md)

## Programs and PowerShell module
Requirements: PowerShell 7 and the [.NET 10 SDK](https://dotnet.microsoft.com/download). The PowerShell archive also requires the module `Microsoft.PowerShell.PlatyPS` 1.0 or later, which converts the help in `docs/GCIE` for `Get-Help` (`Install-PSResource Microsoft.PowerShell.PlatyPS`). All archives can be built on any platform. However, the Linux and macOS archives should be built on Linux or macOS, as Windows cannot mark the program as executable.
```
./build.ps1
```
The archives are written to `dist/`. `tests/Test-Build.ps1` tests an archive on the current platform (requires Python 3):
```
./tests/Test-Build.ps1 ./dist/GCIE-<version>-linux-x64.tar.xz
```
The version is taken from `src/Directory.Build.props` and can be overridden with `-Version` (for example `./build.ps1 -Version 26.12.15`).

## Web app
`src/GCIE.Web` contains the [web app](https://spodi.github.io/GCIE/). It is not part of `build.ps1` and the releases. To build it and start it on the local computer:
```
dotnet publish src/GCIE.Web -c Release -o dist/web
./src/GCIE.Web/Start-WebApp.ps1
```
`tests/test_webapp.py` tests the built web app in Chromium and Firefox (requires Python 3 and [Playwright](https://playwright.dev/python/)):
```
python3 tests/test_webapp.py dist/web/wwwroot
```

## GitHub Actions and releases
Every change is built by GitHub Actions, and the archives are tested on Windows and Linux. Their names contain the date and the short hash of the commit (`GCIE-<YY.MM.DD>-<hash>-<variant>`). The macOS archive is only tested for releases. The web app is tested in Chromium and Firefox, and published on GitHub Pages if all tests pass on the branch `main`.

Releases are created with the workflow "Release" (Actions > Release > Run workflow, only on `main`). The version is the date of the last commit (`YY.MM.DD`), with a number for further releases with the same date (`YY.MM.DD.1`). The workflow builds and tests all archives with this version and attaches them to a draft release, which is then published manually. Only then GitHub creates the tag (`cs-<version>`). Tags of the PowerShell version start with `ps-`.
