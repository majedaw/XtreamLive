<#
  Downloads the mpv playback engine (libmpv-2.dll) into src\XtreamLive\native\.

  The DLL is ~117 MB, which is over GitHub's 100 MB file limit, so it is NOT stored in this
  repository. Run this once after cloning, before the first build:

      pwsh tools\fetch-libmpv.ps1

  Options:
      -Force      Re-download even if the DLL is already there.
      -Archive    Use a .7z you already downloaded instead of fetching one.

  Source: the shinchiro libmpv builds at
  https://sourceforge.net/projects/mpv-player-windows/files/libmpv/
  The plain (non "-v3") x86_64 build is chosen, because the -v3 builds need a newer CPU.

  Known-good version at the time of writing: v0.42.0-248-g97f1d5071
  (SHA256 C9DF787DF3DA482524D5156819B5DBD348FC7DAA9B93F2D35F5DAD234B1EB1EA, 123,031,552 bytes).
  Newer builds are normally fine - libmpv keeps its ABI within the 2.x series.
#>
param(
    [switch] $Force,
    [string] $Archive
)
$ErrorActionPreference = 'Stop'

$root   = Split-Path $PSScriptRoot -Parent
$native = Join-Path $root 'src\XtreamLive\native'
$target = Join-Path $native 'libmpv-2.dll'

if ((Test-Path $target) -and -not $Force) {
    $mb = [math]::Round((Get-Item $target).Length / 1MB, 1)
    Write-Host "libmpv-2.dll is already in place ($mb MB). Use -Force to re-download." -ForegroundColor Green
    return
}

New-Item -ItemType Directory -Force $native | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) ("libmpv-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null

try {
    # ---- 1. Get the archive -------------------------------------------------
    if ($Archive) {
        if (-not (Test-Path $Archive)) { throw "Archive not found: $Archive" }
        $sevenZip = (Get-Item $Archive).FullName
        Write-Host "Using archive $sevenZip" -ForegroundColor Cyan
    }
    else {
        Write-Host 'Looking up the newest libmpv build...' -ForegroundColor Cyan
        $feed = Invoke-RestMethod 'https://sourceforge.net/projects/mpv-player-windows/rss?path=/libmpv' `
                                  -Headers @{ 'User-Agent' = 'XtreamLive-build' }

        # Plain x86_64 build only: the "-v3" ones require an x86-64-v3 CPU.
        $entry = $feed |
            Where-Object { $_.title.'#cdata-section' -match 'mpv-dev-x86_64-\d{8}-git-[0-9a-f]+\.7z$' } |
            Select-Object -First 1
        if (-not $entry) { throw 'Could not find a libmpv build in the SourceForge feed. Download one manually from https://sourceforge.net/projects/mpv-player-windows/files/libmpv/ and pass it with -Archive.' }

        $name = Split-Path $entry.title.'#cdata-section' -Leaf
        $sevenZip = Join-Path $work $name
        Write-Host "Downloading $name ..." -ForegroundColor Cyan
        Invoke-WebRequest $entry.link -OutFile $sevenZip -UseBasicParsing -Headers @{ 'User-Agent' = 'XtreamLive-build' }
        Write-Host ("Downloaded {0:N1} MB" -f ((Get-Item $sevenZip).Length / 1MB)) -ForegroundColor DarkGray
    }

    # ---- 2. Find 7-Zip ------------------------------------------------------
    $sevenExe = (Get-Command 7z -ErrorAction SilentlyContinue).Source
    if (-not $sevenExe) {
        foreach ($c in @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe")) {
            if (Test-Path $c) { $sevenExe = $c; break }
        }
    }
    if (-not $sevenExe) {
        Write-Host '7-Zip not found - installing it with winget...' -ForegroundColor Yellow
        winget install --id 7zip.7zip -e --silent --accept-source-agreements --accept-package-agreements
        foreach ($c in @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe")) {
            if (Test-Path $c) { $sevenExe = $c; break }
        }
    }
    if (-not $sevenExe) { throw '7-Zip is needed to unpack the .7z. Install it (https://www.7-zip.org) and run this again.' }

    # ---- 3. Extract and install --------------------------------------------
    Write-Host 'Extracting libmpv-2.dll ...' -ForegroundColor Cyan
    & $sevenExe e $sevenZip "-o$work" 'libmpv-2.dll' -y | Out-Null
    if ($LASTEXITCODE) { throw "7-Zip failed with exit code $LASTEXITCODE." }

    $dll = Join-Path $work 'libmpv-2.dll'
    if (-not (Test-Path $dll)) { throw 'libmpv-2.dll was not found inside the archive.' }

    Copy-Item $dll $target -Force
    $info = Get-Item $target
    Write-Host ""
    Write-Host ("Installed {0}" -f $target) -ForegroundColor Green
    Write-Host ("  version {0}, {1:N1} MB" -f $info.VersionInfo.FileVersion, ($info.Length / 1MB)) -ForegroundColor DarkGray
    Write-Host "You can now build: dotnet build src\XtreamLive\XtreamLive.csproj" -ForegroundColor DarkGray
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
