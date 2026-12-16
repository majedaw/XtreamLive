<#
  Builds an XtreamLive release with Velopack: the installer (XtreamLive-win-Setup.exe) and the update packages.

    .\release.ps1 -Version 1.0.3
        Build only (fetches the previous GitHub release first so a small "delta" update is made). Output in .\releases\

    .\release.ps1 -Version 1.0.3 -Upload
        Also publishes it to GitHub Releases (https://github.com/majedaw/XtreamLive), where installed apps find it.
        Needs a GitHub token with write access to the repo in $env:GITHUB_TOKEN (never stored by this script).

  Version numbers must go up every release (1.0.0 -> 1.0.1 -> 1.1.0 ...), or installed apps won't see it.
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $RepoUrl = 'https://github.com/majedaw/XtreamLive',
    [switch] $Upload
)
$ErrorActionPreference = 'Stop'
$root     = $PSScriptRoot
$project  = Join-Path $root 'src\XtreamLive\XtreamLive.csproj'
$publish  = Join-Path $root 'publish'
$releases = Join-Path $root 'releases'

if (Get-Process XtreamLive -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$publish*" }) {
    throw "Close XtreamLive (the copy running from $publish) first."
}

Write-Host "== Publishing XtreamLive $Version" -ForegroundColor Cyan
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:Version=$Version -o $publish
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

New-Item -ItemType Directory -Force $releases | Out-Null
if ($RepoUrl) {
    Write-Host "== Fetching the previous release (for delta updates)" -ForegroundColor Cyan
    $tokenArgs = @(); if ($env:GITHUB_TOKEN) { $tokenArgs = @('--token', $env:GITHUB_TOKEN) }
    vpk download github --repoUrl $RepoUrl -o $releases @tokenArgs
    if ($LASTEXITCODE) { Write-Warning 'No previous release found; this one will be full-size only.' }
}

Write-Host "== Packing" -ForegroundColor Cyan
vpk pack --packId XtreamLive --packVersion $Version --packDir $publish --mainExe XtreamLive.exe --runtime win-x64 `
         --icon (Join-Path $root 'src\XtreamLive\Assets\XtreamLive.ico') `
         --packTitle XtreamLive --packAuthors XtreamLive -o $releases
if ($LASTEXITCODE) { throw 'vpk pack failed' }

if ($Upload) {
    if (-not $RepoUrl) { throw '-Upload needs -RepoUrl' }
    if (-not $env:GITHUB_TOKEN) { throw 'Set $env:GITHUB_TOKEN to a GitHub token that can write releases to the repo.' }
    Write-Host "== Uploading to GitHub Releases" -ForegroundColor Cyan
    vpk upload github --repoUrl $RepoUrl --token $env:GITHUB_TOKEN -o $releases --publish `
                      --releaseName "XtreamLive $Version" --tag "v$Version"
    if ($LASTEXITCODE) { throw 'vpk upload failed' }
}

Write-Host "`nDone. Installer: $(Join-Path $releases 'XtreamLive-win-Setup.exe')" -ForegroundColor Green
