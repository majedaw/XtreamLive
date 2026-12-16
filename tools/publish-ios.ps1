<#
  Sends the iPhone app's source (ios\ folder) and its build workflow (.github\workflows\ios.yml) to GitHub
  as ONE commit. GitHub then builds the app on its Mac machines and publishes XtreamLive-iOS.ipa
  as the release "ios-<version>" (see .github\workflows\ios.yml).
    .\tools\publish-ios.ps1 -Message "iPhone app: first version"
  Uses the GitHub token saved by upload-release.ps1 (DPAPI-encrypted in %AppData%\XtreamLive-dev).
  Only the iPhone files are sent; the Windows and TV source stays on this PC.
#>
param([string] $Message = 'iPhone app update', [string] $RepoUrl = 'https://github.com/majedaw/XtreamLive')
$ErrorActionPreference = 'Stop'
$repo = ([Uri]$RepoUrl).AbsolutePath.Trim('/')
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$tokenFile = Join-Path $env:APPDATA 'XtreamLive-dev\github-token.dat'
if (-not (Test-Path $tokenFile)) { throw 'No saved GitHub token. Run .\upload-release.ps1 once first.' }
$sec = (Get-Content $tokenFile -Raw).Trim() | ConvertTo-SecureString
$p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
try {
    $h = @{ Authorization = "Bearer $([Runtime.InteropServices.Marshal]::PtrToStringBSTR($p))"; 'User-Agent' = 'XtreamLive-release'; Accept = 'application/vnd.github+json' }
    $api = "https://api.github.com/repos/$repo"
    function Invoke-Gh($method, $path, $body) {
        $req = @{ Uri = "$api$path"; Method = $method; Headers = $h }
        if ($body) { $req.Body = ($body | ConvertTo-Json -Depth 10 -Compress); $req.ContentType = 'application/json' }
        Invoke-RestMethod @req
    }

    $branch = (Invoke-Gh Get '' $null).default_branch
    $head = (Invoke-Gh Get "/git/ref/heads/$branch" $null).object.sha
    $baseTree = (Invoke-Gh Get "/git/commits/$head" $null).tree.sha

    $files = @(Get-ChildItem (Join-Path $root 'ios') -Recurse -File | Where-Object { $_.FullName -notmatch '\\(build|DerivedData|\.build)\\|\.xcodeproj\\|\.DS_Store' })
    $files += Get-Item (Join-Path $root '.github\workflows\ios.yml')
    Write-Host "Sending $($files.Count) files to $repo ($branch)..."
    $tree = foreach ($f in $files) {
        $rel = $f.FullName.Substring($root.Length + 1).Replace('\', '/')
        $blob = Invoke-Gh Post '/git/blobs' @{ content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName)); encoding = 'base64' }
        @{ path = $rel; mode = '100644'; type = 'blob'; sha = $blob.sha }
    }
    try {
        $newTree = Invoke-Gh Post '/git/trees' @{ base_tree = $baseTree; tree = @($tree) }
        $commit = Invoke-Gh Post '/git/commits' @{ message = $Message; tree = $newTree.sha; parents = @($head) }
        Invoke-Gh Patch "/git/refs/heads/$branch" @{ sha = $commit.sha } | Out-Null
    } catch {
        $code = $_.Exception.Response.StatusCode.value__
        if ($code -in 403, 404, 422) {
            Write-Host ''
            Write-Host 'GitHub refused the commit. The token needs one more permission because it adds a build workflow:' -ForegroundColor Yellow
            Write-Host '  github.com > Settings > Developer settings > Fine-grained tokens > (your XtreamLive token) > Edit' -ForegroundColor Yellow
            Write-Host '  Repository permissions: "Workflows" = Read and write. Save, then run this again.' -ForegroundColor Yellow
            exit 1
        }
        throw
    }
    Write-Host "Sent: $RepoUrl/commit/$($commit.sha)" -ForegroundColor Green
    Write-Host "Build progress: $RepoUrl/actions  (about 5-10 minutes)" -ForegroundColor Green
}
finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
