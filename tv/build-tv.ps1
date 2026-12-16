<#
  Builds the Google TV app: tv\out\XtreamLive-TV.apk
    .\tv\build-tv.ps1 -Version 1.0.0

  The release signing key is C:\Android\keys\xtreamlive-tv.jks (made on first run; keep it safe:
  every future version must be signed with the same key or the TV won't accept it as an update).
  Its password is stored next to it, encrypted with your Windows login (DPAPI).
#>
param([Parameter(Mandatory)] [string] $Version)
$ErrorActionPreference = 'Stop'
$env:JAVA_HOME = (Get-ChildItem 'C:\Android\jdk-x' -Directory | Select-Object -First 1).FullName
$env:ANDROID_HOME = 'C:\Android\sdk'
$env:GRADLE_USER_HOME = 'C:\Android\gradle-home'
$keys = 'C:\Android\keys'
$jks = Join-Path $keys 'xtreamlive-tv.jks'
$passFile = Join-Path $keys 'xtreamlive-tv.pass'

if (-not (Test-Path $jks)) {
    Write-Host '== Creating the release signing key' -ForegroundColor Cyan
    New-Item -ItemType Directory -Force $keys | Out-Null
    $bytes = New-Object byte[] 24; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $pw = [Convert]::ToBase64String($bytes) -replace '[+/=]', 'x'
    $ErrorActionPreference = 'Continue'   # keytool prints progress on stderr
    & "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -keystore $jks -alias xtreamlive -keyalg RSA -keysize 4096 -validity 36500 `
        -storepass $pw -keypass $pw -dname 'CN=XtreamLive TV' 2>$null | Out-Null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -or -not (Test-Path $jks)) { throw 'keytool failed' }
    ConvertTo-SecureString $pw -AsPlainText -Force | ConvertFrom-SecureString | Set-Content $passFile -Encoding ascii
}
$sec = (Get-Content $passFile -Raw).Trim() | ConvertTo-SecureString
$env:XL_KEYSTORE = $jks
$env:XL_KEYSTORE_PASS = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))

# versionCode from the version: 1.2.3 -> 10203
$p = ($Version.Split('.') + @('0', '0')) | Select-Object -First 3 | ForEach-Object { [int]$_ }
$code = $p[0] * 10000 + $p[1] * 100 + $p[2]

Push-Location $PSScriptRoot
try {
    Write-Host "== Building XtreamLive TV $Version" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'   # Gradle prints warnings on stderr
    & .\gradlew.bat assembleRelease "-Pvname=$Version" "-Pvcode=$code" --console=plain
    if ($LASTEXITCODE) {
        # Usually a file briefly locked by antivirus ("used by another process"): wait and try once more.
        Write-Host '== Build hit an error, retrying once' -ForegroundColor Yellow
        Start-Sleep -Seconds 3
        & .\gradlew.bat assembleRelease "-Pvname=$Version" "-Pvcode=$code" --console=plain
    }
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE) { throw 'Gradle build failed' }
    New-Item -ItemType Directory -Force out | Out-Null
    Copy-Item app\build\outputs\apk\release\app-release.apk out\XtreamLive-TV.apk -Force
    Write-Host "`nDone: $(Resolve-Path out\XtreamLive-TV.apk)" -ForegroundColor Green
}
finally {
    Pop-Location
    Remove-Item Env:XL_KEYSTORE_PASS -ErrorAction SilentlyContinue
}
