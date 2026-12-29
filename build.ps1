<#
.SYNOPSIS
    Builds, tests, audits architecture compliance, and packages FastDeploy CLI (.NET 10),
    Android Companion App (Kotlin Compose + Hilt + R8), and the Inno Setup Windows installer.
#>
param(
    [string]$Version = "",
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($Version)) {
    $versionFile = Join-Path $RepoRoot "VERSION"
    if (Test-Path $versionFile) {
        $Version = (Get-Content -Path $versionFile -Raw).Trim()
    } else {
        $Version = "0.0.4"
    }
}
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

function Invoke-AndroidArchitectureSelfAudit {
    Write-Host "    Running Android Architecture Section 10 self-audit..." -ForegroundColor Cyan
    $mainSrc = Join-Path $RepoRoot "android\app\src\main\java"
    $ktFiles = Get-ChildItem -Path $mainSrc -Recurse -Filter "*.kt"
    $violations = @()

    foreach ($file in $ktFiles) {
        $rel = $file.FullName.Substring($mainSrc.Length + 1)
        $lines = Get-Content -Path $file.FullName
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $line = $lines[$i]
            $lineNum = $i + 1

            if ($line -match '\bGlobalScope\b') {
                $violations += "${rel}:${lineNum} [DATA-05/ANTI-06] GlobalScope usage"
            }
            if (($rel -notmatch '(^|\\)di\\') -and ($line -match 'Dispatchers\.(IO|Default)')) {
                $violations += "${rel}:${lineNum} [DATA-04/ANTI-06] Hardcoded Dispatcher outside di/"
            }
            if ($line -match '(?<!private\s)val\s+\w+.*MutableStateFlow') {
                $violations += "${rel}:${lineNum} [ARCH-05/ANTI-03] Public MutableStateFlow"
            }
            if (($file.Name -like "*ViewModel.kt") -and ($line -match '(Channel<|MutableSharedFlow<)')) {
                $violations += "${rel}:${lineNum} [UI-07/ANTI-04] One-shot ViewModel event channel"
            }
            if (($file.Name -like "*ViewModel.kt" -or $rel -match '(^|\\)data\\repository\\') -and ($line -match 'import\s+android\.(content\.Context|view\.View)')) {
                $violations += "${rel}:${lineNum} [UI-03/ANTI-02] Context/View import in ViewModel or Repository"
            }
            if ($line -match '\.collectAsState\(') {
                $violations += "${rel}:${lineNum} [UI-06/ANTI-05] Non-lifecycle-aware collectAsState()"
            }
        }
    }

    if ($violations.Count -gt 0) {
        throw "Android Architecture Self-Audit FAILED:`n" + ($violations -join "`n")
    }
    Write-Host "    Android Architecture Self-Audit PASSED (0 violations across $($ktFiles.Count) Kotlin files)." -ForegroundColor Green
}

Write-Host "==> FastDeploy Build (v$Version)" -ForegroundColor Cyan

# Clean staging
if (Test-Path $StagingDir) { Remove-Item -Recurse -Force $StagingDir }
New-Item -ItemType Directory -Force -Path $StagingCli, $StagingCompanion, $ArtifactsDir | Out-Null

# 1. C# Clean CLI test (Unit, CLI, Architecture) & framework-dependent publish
Write-Host "`n[1/4] Building & testing C# Clean CLI (Domain/Application/Infrastructure/Cli)..." -ForegroundColor Yellow
if (-not $SkipTests) {
    dotnet test (Join-Path $RepoRoot "cli\FastDeploy.sln") --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "CLI test suites failed." }
}

dotnet publish (Join-Path $RepoRoot "cli\src\FastDeploy.Cli\FastDeploy.Cli.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained false `
    -p:Version=$Version `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    --output $StagingCli
if ($LASTEXITCODE -ne 0) { throw "CLI publish failed." }

# Ensure zero debug symbol files (.pdb) are staged into the installer
Get-ChildItem -Path $StagingCli -Filter "*.pdb" -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force

# 2. Android Companion App audit, unit tests & R8 release APK build
Write-Host "`n[2/4] Auditing & building Android Companion App (com.quartztech.fastdeploy)..." -ForegroundColor Yellow
Invoke-AndroidArchitectureSelfAudit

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
        $verMatch = [regex]::Match($Version, '^(\d+)\.(\d+)\.(\d+)')
        $versionCode = if ($verMatch.Success) {
            [Math]::Max(1, ([int]$verMatch.Groups[1].Value * 10000) + ([int]$verMatch.Groups[2].Value * 100) + [int]$verMatch.Groups[3].Value)
        } else {
            1
        }
        $gradleArgs = @("--no-daemon", "-PversionName=$Version", "-PversionCode=$versionCode")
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
