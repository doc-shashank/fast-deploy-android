<#
.SYNOPSIS
    Builds and tests FastDeploy CLI (.NET 10), Android Companion App (Kotlin Compose),
    and packages the Windows Inno Setup installer.
#>
param(
    [string]$Version = "0.0.1",
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$StagingDir = Join-Path $RepoRoot "staging"
$StagingCli = Join-Path $StagingDir "cli"
$StagingCompanion = Join-Path $StagingDir "companion"
$ArtifactsDir = Join-Path $RepoRoot "artifacts"

function Resolve-Jdk21 {
    if ($env:FASTDEPLOY_JDK21 -and (Test-Path $env:FASTDEPLOY_JDK21)) {
        return $env:FASTDEPLOY_JDK21
    }
    $gradleJdks = Join-Path $env:USERPROFILE ".gradle\jdks"
    if (Test-Path $gradleJdks) {
        $match = Get-ChildItem -Path $gradleJdks -Directory -Filter "*21*" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($match) { return $match.FullName }
    }
    return $env:JAVA_HOME
}

function Resolve-AndroidSdk {
    foreach ($candidate in @(
        $env:ANDROID_HOME,
        $env:ANDROID_SDK_ROOT,
        (Join-Path $env:LOCALAPPDATA "Android\Sdk"),
        (Join-Path $env:USERPROFILE ".android\sdk")
    )) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }
    return $null
}

function Resolve-InnoSetupCompiler {
    $onPath = Get-Command "iscc" -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }

    foreach ($candidate in @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )) {
        if (Test-Path $candidate) { return $candidate }
    }
    return $null
}

Write-Host "==> FastDeploy Build (v$Version)" -ForegroundColor Cyan

# Clean staging
if (Test-Path $StagingDir) { Remove-Item -Recurse -Force $StagingDir }
New-Item -ItemType Directory -Force -Path $StagingCli, $StagingCompanion, $ArtifactsDir | Out-Null

# 1. C# CLI test & framework-dependent publish
Write-Host "`n[1/4] Building & publishing C# CLI..." -ForegroundColor Yellow
if (-not $SkipTests) {
    dotnet test (Join-Path $RepoRoot "cli\FastDeploy.sln") --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "CLI unit tests failed." }
}

dotnet publish (Join-Path $RepoRoot "cli\src\FastDeploy.Cli\FastDeploy.Cli.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained false `
    -p:Version=$Version `
    --output $StagingCli
if ($LASTEXITCODE -ne 0) { throw "CLI publish failed." }

# 2. Android Companion App test & APK build
Write-Host "`n[2/4] Building Android Companion App (com.quartztech.fastdeploy)..." -ForegroundColor Yellow
$jdk21 = Resolve-Jdk21
$androidSdk = Resolve-AndroidSdk
if (-not $androidSdk) { throw "Android SDK not found. Set ANDROID_HOME." }

Write-Host "    Using JAVA_HOME:    $jdk21"
Write-Host "    Using ANDROID_HOME: $androidSdk"

$prevJavaHome = $env:JAVA_HOME
$prevAndroidHome = $env:ANDROID_HOME
try {
    if ($jdk21) { $env:JAVA_HOME = $jdk21 }
    $env:ANDROID_HOME = $androidSdk

    Push-Location (Join-Path $RepoRoot "android")
    try {
        $gradleArgs = @()
        if (-not $SkipTests) { $gradleArgs += "testDebugUnitTest" }
        $gradleArgs += "assembleRelease"
        & .\gradlew.bat @gradleArgs
        if ($LASTEXITCODE -ne 0) { throw "Android Gradle build failed." }
    } finally {
        Pop-Location
    }
} finally {
    $env:JAVA_HOME = $prevJavaHome
    $env:ANDROID_HOME = $prevAndroidHome
}

# 3. Stage Companion APK
Write-Host "`n[3/4] Staging Companion APK..." -ForegroundColor Yellow
$apkPath = Join-Path $RepoRoot "android\app\build\outputs\apk\release\app-release.apk"
if (-not (Test-Path $apkPath)) {
    $apkPath = Join-Path $RepoRoot "android\app\build\outputs\apk\release\app-release-unsigned.apk"
}
if (-not (Test-Path $apkPath)) { throw "Compiled Companion APK not found." }

Copy-Item -Path $apkPath -Destination (Join-Path $StagingCompanion "fastdeploy-companion.apk") -Force
Copy-Item -Path $apkPath -Destination (Join-Path $ArtifactsDir "fastdeploy-companion-$Version.apk") -Force

# 4. Inno Setup Windows Installer
if (-not $SkipInstaller) {
    Write-Host "`n[4/4] Compiling Inno Setup installer..." -ForegroundColor Yellow
    $iscc = Resolve-InnoSetupCompiler
    if (-not $iscc) {
        throw "Inno Setup compiler (ISCC.exe) not found. Install Inno Setup 6 or run with -SkipInstaller."
    }
    Write-Host "    Using ISCC: $iscc"
    & $iscc "/DAppVersion=$Version" (Join-Path $RepoRoot "installer\fastdeploy.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }
}

Write-Host "`nBuild succeeded! Outputs in $ArtifactsDir" -ForegroundColor Green
Get-ChildItem $ArtifactsDir | Select-Object Name, Length
