<#
  Publishes the Google TV app (tv\out\XtreamLive-TV.apk) to GitHub Releases with the tag "tv-<version>".
    .\tv\upload-tv.ps1 -Version 1.0.0

  Uses the same saved GitHub token as upload-release.ps1 (DPAPI-encrypted in %AppData%\XtreamLive-dev).
  The release is NOT marked "latest", so the Windows app's auto-update keeps following the v* releases.
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $RepoUrl = 'https://github.com/majedaw/XtreamLive'
)
$ErrorActionPreference = 'Stop'
$tokenFile = Join-Path $env:APPDATA 'XtreamLive-dev\github-token.dat'
$apk = Join-Path $PSScriptRoot 'out\XtreamLive-TV.apk'
$repo = ([Uri]$RepoUrl).AbsolutePath.Trim('/')
$tag = "tv-$Version"
$assetName = 'XtreamLive-TV.apk'

if (-not (Test-Path $apk)) { throw "Build it first: .\tv\build-tv.ps1 -Version $Version" }

# Make sure the APK really is this version.
$aapt = Get-ChildItem 'C:\Android\sdk\build-tools' -Recurse -Filter aapt2.exe | Select-Object -Last 1
if ($aapt) {
    $badging = & $aapt.FullName dump badging $apk | Select-Object -First 1
    if ($badging -notmatch "versionName='$([regex]::Escape($Version))'") {
        throw "The APK is not version $Version ($badging). Build it first: .\tv\build-tv.ps1 -Version $Version"
    }
}

function Read-SavedToken {
    if (-not (Test-Path $tokenFile)) { return $null }
    try { return (Get-Content $tokenFile -Raw).Trim() | ConvertTo-SecureString } catch { return $null }
}
function Read-NewToken {
    Write-Host 'Token: github.com > Settings > Developer settings > Fine-grained tokens,' -ForegroundColor DarkGray
    Write-Host '       repository XtreamLive only, permission "Contents: Read and write".' -ForegroundColor DarkGray
    $s = Read-Host 'Paste your GitHub token (hidden)' -AsSecureString
    New-Item -ItemType Directory -Force (Split-Path $tokenFile) | Out-Null
    $s | ConvertFrom-SecureString | Set-Content $tokenFile -Encoding ascii
    $s
}
function Get-Plain([securestring] $s) {
    $p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($p) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
}
function Test-Token([securestring] $s) {
    try {
        $r = Invoke-RestMethod "https://api.github.com/repos/$repo" -Headers @{ Authorization = "Bearer $(Get-Plain $s)"; 'User-Agent' = 'XtreamLive-release' }
        [bool]$r.permissions.push
    } catch { $false }
}

Write-Host "Publishing XtreamLive TV $Version to $RepoUrl" -ForegroundColor Cyan
$secure = Read-SavedToken
if ($secure -and -not (Test-Token $secure)) {
    Write-Warning 'The saved token no longer works. Enter a new one.'
    Remove-Item $tokenFile -Force; $secure = $null
}
if (-not $secure) {
    $secure = Read-NewToken
    if (-not (Test-Token $secure)) { Remove-Item $tokenFile -Force; throw 'GitHub rejected that token. Nothing was uploaded.' }
}

$h = @{ Authorization = "Bearer $(Get-Plain $secure)"; 'User-Agent' = 'XtreamLive-release'; Accept = 'application/vnd.github+json' }
try {
    # Reuse the release if this tag already exists, otherwise create it.
    $rel = $null
    try { $rel = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/tags/$tag" -Headers $h } catch { }
    if (-not $rel) {
        $body = @{
            tag_name    = $tag
            name        = "XtreamLive TV $Version"
            body        = "Google TV / Android TV app. Install XtreamLive-TV.apk on the TV (Downloader app or USB). Installed copies update themselves from here."
            make_latest = 'false'
        } | ConvertTo-Json
        $rel = Invoke-RestMethod "https://api.github.com/repos/$repo/releases" -Method Post -Headers $h -Body $body -ContentType 'application/json'
    }
    foreach ($a in @($rel.assets | Where-Object name -eq $assetName)) {
        Invoke-RestMethod "https://api.github.com/repos/$repo/releases/assets/$($a.id)" -Method Delete -Headers $h | Out-Null
    }
    Write-Host "Uploading $assetName ($([math]::Round((Get-Item $apk).Length / 1MB, 1)) MB)..."
    $up = Invoke-RestMethod "https://uploads.github.com/repos/$repo/releases/$($rel.id)/assets?name=$assetName" `
        -Method Post -Headers $h -InFile $apk -ContentType 'application/vnd.android.package-archive'
    Write-Host "`nPublished: $($rel.html_url)" -ForegroundColor Green
    Write-Host "Type this in Downloader on the TV:" -ForegroundColor Green
    Write-Host "  $($up.browser_download_url)" -ForegroundColor White
}
finally { $h = $null }
