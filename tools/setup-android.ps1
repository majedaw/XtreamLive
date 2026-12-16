<#
  One-time setup of the Android build tools in C:\Android (no admin):
  Microsoft OpenJDK 17, Android SDK (cmdline-tools, platform-tools, platform 35, build-tools 35), Gradle 8.11.1.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = 'C:\Android'
New-Item -ItemType Directory -Force $root, "$root\dl" | Out-Null

function Get-Zip($url, $name, $dest) {
    $zip = Join-Path "$root\dl" $name
    if (-not (Test-Path $zip)) { Write-Host "Downloading $name"; Invoke-WebRequest $url -OutFile $zip -UseBasicParsing }
    if (-not (Test-Path $dest)) { Write-Host "Extracting $name"; Expand-Archive $zip $dest -Force }
}

# JDK 17
Get-Zip 'https://aka.ms/download-jdk/microsoft-jdk-17-windows-x64.zip' 'jdk17.zip' "$root\jdk-x"
$jdk = Get-ChildItem "$root\jdk-x" -Directory | Select-Object -First 1
$env:JAVA_HOME = $jdk.FullName

# Android command-line tools -> sdk\cmdline-tools\latest
$sdk = "$root\sdk"
if (-not (Test-Path "$sdk\cmdline-tools\latest\bin\sdkmanager.bat")) {
    Get-Zip 'https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip' 'cmdline-tools.zip' "$root\clt-x"
    New-Item -ItemType Directory -Force "$sdk\cmdline-tools" | Out-Null
    Move-Item "$root\clt-x\cmdline-tools" "$sdk\cmdline-tools\latest"
}
$env:ANDROID_HOME = $sdk
$sm = "$sdk\cmdline-tools\latest\bin\sdkmanager.bat"
# The user agreed to the Android SDK License Agreement.
$yes = Join-Path "$root\dl" 'yes.txt'
[IO.File]::WriteAllText($yes, ("y`r`n" * 30))
cmd /c "`"$sm`" --sdk_root=$sdk --licenses < `"$yes`"" | Out-Null
cmd /c "`"$sm`" --sdk_root=$sdk platform-tools `"platforms;android-35`" `"build-tools;35.0.0`" < `"$yes`""
if ($LASTEXITCODE) { throw 'sdkmanager failed' }

# Gradle
Get-Zip 'https://services.gradle.org/distributions/gradle-8.11.1-bin.zip' 'gradle.zip' "$root\gradle-x"

Write-Host "`nJAVA_HOME=$env:JAVA_HOME"
Write-Host "ANDROID_HOME=$sdk"
Write-Host "GRADLE=$((Get-ChildItem "$root\gradle-x" -Directory | Select-Object -First 1).FullName)\bin\gradle.bat"
Write-Host 'Android tools ready.' -ForegroundColor Green
