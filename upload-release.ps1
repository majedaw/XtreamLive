<#
  Publishes the newest release already built in .\releases\ to GitHub Releases.
    .\upload-release.ps1 -Version 1.0.5
    .\upload-release.ps1 -ForgetToken      # delete the saved token

  The GitHub token is asked for once (hidden input) and saved encrypted with your Windows login (DPAPI)
  in %AppData%\XtreamLive-dev\github-token.dat - outside the project, so it never ends up in a release.
  Only your Windows account on this PC can decrypt it. If GitHub rejects it (expired or deleted),
  it is thrown away and you're asked for a new one.
#>
param(
    [string] $Version,
    [string] $RepoUrl = 'https://github.com/majedaw/XtreamLive',
    [switch] $ForgetToken
)
$ErrorActionPreference = 'Stop'
$tokenFile = Join-Path $env:APPDATA 'XtreamLive-dev\github-token.dat'

if ($ForgetToken) {
    Remove-Item $tokenFile -Force -ErrorAction SilentlyContinue
    Write-Host 'Saved GitHub token deleted.' -ForegroundColor Green
    return
}
if (-not $Version) { throw 'Give the version to publish, e.g. -Version 1.0.5' }

$releases = Join-Path $PSScriptRoot 'releases'
if (-not (Test-Path (Join-Path $releases "XtreamLive-$Version-full.nupkg"))) { throw "Build $Version first: .\release.ps1 -Version $Version" }
$repo = ([Uri]$RepoUrl).AbsolutePath.Trim('/')

function Read-SavedToken {
    if (-not (Test-Path $tokenFile)) { return $null }
    try { return (Get-Content $tokenFile -Raw).Trim() | ConvertTo-SecureString } catch { return $null }
}

function Read-NewToken {
    Write-Host 'Token: github.com > Settings > Developer settings > Fine-grained tokens,' -ForegroundColor DarkGray
    Write-Host '       repository XtreamLive only, permission "Contents: Read and write".' -ForegroundColor DarkGray
    $s = Read-Host 'Paste your GitHub token (hidden)' -AsSecureString
    New-Item -ItemType Directory -Force (Split-Path $tokenFile) | Out-Null
    $s | ConvertFrom-SecureString | Set-Content $tokenFile -Encoding ascii   # DPAPI, current user only
    Write-Host 'Token saved (encrypted) for next time.' -ForegroundColor DarkGray
    $s
}

function Test-Token([securestring] $s) {
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try {
        $t = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
        $r = Invoke-RestMethod "https://api.github.com/repos/$repo" -Headers @{ Authorization = "Bearer $t"; 'User-Agent' = 'XtreamLive-release' }
        return [bool]$r.permissions.push
    }
    catch { return $false }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

Write-Host "Publishing XtreamLive $Version to $RepoUrl" -ForegroundColor Cyan
$secure = Read-SavedToken
if ($secure -and -not (Test-Token $secure)) {
    Write-Warning 'The saved token no longer works (expired, deleted or missing write access). Enter a new one.'
    Remove-Item $tokenFile -Force
    $secure = $null
}
if (-not $secure) {
    $secure = Read-NewToken
    if (-not (Test-Token $secure)) {
        Remove-Item $tokenFile -Force
        throw 'GitHub rejected that token, or it cannot write to the repo. Nothing was saved or uploaded.'
    }
}

$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
    vpk upload github --repoUrl $RepoUrl --token $token -o $releases --publish `
                      --releaseName "XtreamLive $Version" --tag "v$Version"
    if ($LASTEXITCODE) { throw 'Upload failed (see above).' }
    Write-Host "`nPublished: $RepoUrl/releases/tag/v$Version" -ForegroundColor Green
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    Remove-Variable token -ErrorAction SilentlyContinue
}
