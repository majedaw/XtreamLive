<#
  Publishes README.md to the GitHub repo's front page and sets the short "About" description.
    .\tools\publish-readme.ps1
  Uses the GitHub token saved by upload-release.ps1 (DPAPI-encrypted in %AppData%\XtreamLive-dev).
#>
param([string] $RepoUrl = 'https://github.com/majedaw/XtreamLive')
$ErrorActionPreference = 'Stop'
$repo = ([Uri]$RepoUrl).AbsolutePath.Trim('/')
$tokenFile = Join-Path $env:APPDATA 'XtreamLive-dev\github-token.dat'
if (-not (Test-Path $tokenFile)) { throw 'No saved GitHub token. Run .\upload-release.ps1 or .\tv\upload-tv.ps1 once first.' }
$sec = (Get-Content $tokenFile -Raw).Trim() | ConvertTo-SecureString
$p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
try {
    $h = @{ Authorization = "Bearer $([Runtime.InteropServices.Marshal]::PtrToStringBSTR($p))"; 'User-Agent' = 'XtreamLive-release'; Accept = 'application/vnd.github+json' }
    $readme = Join-Path $PSScriptRoot '..\README.md'
    $content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($readme))
    $sha = $null
    try { $sha = (Invoke-RestMethod "https://api.github.com/repos/$repo/contents/README.md" -Headers $h).sha } catch { }
    $body = @{ message = 'Describe XtreamLive: features and supported devices'; content = $content }
    if ($sha) { $body.sha = $sha }
    Invoke-RestMethod "https://api.github.com/repos/$repo/contents/README.md" -Method Put -Headers $h `
        -Body ($body | ConvertTo-Json) -ContentType 'application/json' | Out-Null
    Write-Host "README published: $RepoUrl" -ForegroundColor Green

    # The short description at the top of the page needs a token with "Administration" access; try, don't fail.
    try {
        $about = @{ description = 'Live TV player for your own Xtream Codes IPTV subscription. Windows PC and Google TV / Android TV: automatic best quality, one connection, Sports Center.' } | ConvertTo-Json
        Invoke-RestMethod "https://api.github.com/repos/$repo" -Method Patch -Headers $h -Body $about -ContentType 'application/json' | Out-Null
        Write-Host 'About description updated.' -ForegroundColor Green
    } catch { Write-Host 'About description not changed (the token has no admin access). It can be set on the GitHub page instead.' -ForegroundColor Yellow }
}
finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
