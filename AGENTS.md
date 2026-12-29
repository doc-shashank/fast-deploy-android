# AGENTS.md

Guidance for AI coding agents working in the **FastDeploy** (`fast-deploy-android`) repository.

---

## 1. Project Purpose

**FastDeploy** enables developers and AI coding agents to wirelessly deploy Android `.apk` builds from Windows to registered Android devices over Wi-Fi with a mandatory human-in-the-loop approval step on the phone.

It consists of three parts:
1. **Windows CLI (`fastdeploy`, C# / .NET 10):** Manages device aliases, supports Wireless ADB QR pairing and mDNS port discovery, inspects APK metadata and SHA-256 hashes, communicates with the on-device Companion App over an ADB-forwarded loopback HTTP bridge, and executes `adb install`.
2. **Android Companion App (`com.quartztech.fastdeploy`, Kotlin / Jetpack Compose):** Wakes via ADB intent, exposes a loopback-only HTTP bridge (`127.0.0.1:47832`) protected by a per-session token, prompts the user to inspect and approve/deny incoming installs, and tracks installed apps and deployment history in Room.
3. **Windows Installer (`installer/fastdeploy.iss`, Inno Setup 6):** Packages the framework-dependent `.NET 10` CLI alongside the bundled `fastdeploy-companion.apk` and registers `fastdeploy` on Windows `PATH`.

---

## 2. Directory Structure

```text
.
├── .github/workflows/ci-release.yml   # Windows CI build/test/package + auto-tag on VERSION bump
├── VERSION                            # Canonical SemVer (MAJOR.MINOR.PATCH)
├── build.ps1                          # Full build, test, Android self-audit, APK & installer script
├── README.md                          # User- and agent-facing documentation
├── LICENSE                            # GNU AGPL-3.0
├── cli/                               # .NET 10 Clean Architecture CLI solution (FastDeploy.sln)
│   ├── src/
│   │   ├── FastDeploy.Domain/         # Pure domain entities (Device, ApkArtifact), Result, Errors
│   │   ├── FastDeploy.Application/    # Use-case handlers (Deployments, Devices, Diagnostics) & Ports
│   │   ├── FastDeploy.Infrastructure/ # Adapters: AdbGateway, ApkInspector, CompanionBridge,
│   │   │                              #   JsonDeviceRepository, LocalQrPairingServer, CompanionApkLocator
│   │   └── FastDeploy.Cli/            # Composition root (Program.cs), System.CommandLine commands,
│   │                                  #   ExitCodes, CliOutputRenderer
│   └── tests/
│       ├── FastDeploy.UnitTests/      # Unit tests for Domain, Application, and Infrastructure
│       ├── FastDeploy.CliTests/       # In-memory end-to-end CLI invocation & JSON contract tests
│       └── FastDeploy.ArchitectureTests/ # NetArchTest.Rules enforcing Clean Architecture boundaries
├── android/                           # Android Companion App (Gradle + Kotlin DSL + Version Catalog)
│   ├── gradle/libs.versions.toml      # Centralized dependency & plugin versions
│   └── app/src/
│       ├── main/java/com/quartztech/fastdeploy/
│       │   ├── FastDeployApp.kt       # @HiltAndroidApp application entry point
│       │   ├── MainActivity.kt        # Compose host, intent handoff (CONFIRM_INSTALL + token)
│       │   ├── di/                    # Hilt modules (CoroutinesModule, DataModule, DatabaseModule)
│       │   ├── data/
│       │   │   ├── model/             # Pure-Kotlin boundary models (BridgeModels, ManagedApp)
│       │   │   ├── repository/        # SSOT repositories (ManagedAppsRepository, DeployBridgeRepository)
│       │   │   └── source/            # Internal DataSources:
│       │   │       ├── bridge/        #   LocalBridgeServer (loopback HTTP on 127.0.0.1:47832)
│       │   │       ├── local/         #   Room DB, DAOs, entities, ManagedAppLocalDataSource
│       │   │       ├── notifications/ #   InstallNotificationDataSource
│       │   │       └── packages/      #   InstalledPackageDataSource
│       │   └── ui/
│       │       ├── apps/              # ManagedAppsViewModel, ManagedAppsUiState, ManagedAppsRoute,
│       │       │                      #   ManagedAppsScreen, ConfirmInstallSheet, AppHistorySheet
│       │       └── theme/             # Material 3 Compose theme
│       └── test/java/com/quartztech/fastdeploy/ # JVM unit tests (Bridge, Repositories, ViewModel)
└── installer/
    └── fastdeploy.iss                 # Inno Setup 6 script (builds fast-deploy-v<VERSION>-setup.exe)
```

Ignored working/output directories (do not commit): `staging/`, `artifacts/`, `plans/`, `installer/output/`, `bin/`, `obj/`, `android/build/`, `android/app/build/`.

---

## 3. Architecture & Enforced Rules

### 3.1 C# CLI (`cli/`)

Strict 4-layer Clean Architecture verified by `FastDeploy.ArchitectureTests/CleanCliArchitectureTests.cs`:

- **Layer flow:** `FastDeploy.Domain` → `FastDeploy.Application` → `FastDeploy.Infrastructure` & `FastDeploy.Cli`.
- **`FastDeploy.Domain`:** Zero external or framework dependencies (must NOT reference `FastDeploy.Application`, `FastDeploy.Infrastructure`, `FastDeploy.Cli`, `System.CommandLine`, `System.Console`, `System.Text.Json`, or `Microsoft.Extensions`). Domain entities (`Device`, `ApkArtifact`) must have **no public setters**.
- **`FastDeploy.Application`:** Contains use-case handlers (`DeployApp`, `UninstallApp`, `RegisterDevice`, `ListDevices`, `RemoveDevice`, `GetDoctorReport`, `GetLogcat`) and port interfaces (`IAdbGateway`, `IApkInspector`, `ICompanionBridge`, `IDeviceRepository`, `IQrPairingServer`). Must NOT depend on `FastDeploy.Infrastructure`, `FastDeploy.Cli`, `System.CommandLine`, `System.Console`, or `Spectre.Console`.
- **`FastDeploy.Infrastructure`:** Implements ports (`AdbGateway`, `ApkInspector`, `CompanionBridge`, `JsonDeviceRepository`, `LocalQrPairingServer`, `CompanionApkLocator`). Must NOT depend on `FastDeploy.Cli`, `System.CommandLine`, or `Spectre.Console`.
- **`FastDeploy.Cli`:** Composition root using `.NET Generic Host` (`Microsoft.Extensions.Hosting`) and `System.CommandLine 2.0.0`. Classes under `FastDeploy.Cli.Commands` must NOT depend on `FastDeploy.Infrastructure` directly—only on Application handlers/ports.
- **Persistence:** `JsonDeviceRepository` stores registered devices at `%APPDATA%\FastDeploy\devices.json` using atomic temp-file writes and a `SemaphoreSlim` lock.
- **CLI Output & Exit Code Contract:**
  - Global flags on every command: `--json`, `--silent`, `--adb-path <path>`.
  - Logging providers are intentionally cleared in `Program.cs` so `stdout` stays strictly machine-parseable in `--json` mode.
  - Errors go to `stderr` (structured JSON when `--json` is passed).
  - POSIX exit codes (`ExitCodes.cs`): `0` Success, `1` General/Failure, `2` Validation, `3` NotFound, `4` Conflict/Timeout, `5` Unauthorized/Rejected.

### 3.2 Android Companion App (`android/`)

Follows the official Android Guide to App Architecture (`compileSdk = 35`, `minSdk = 26`, `targetSdk = 35`, Kotlin 2.1.20, Jetpack Compose, Hilt, Room, R8 enabled for release).

`build.ps1` runs `Invoke-AndroidArchitectureSelfAudit` over all Kotlin files in `android/app/src/main/java`. Any violation fails the build:
- **No `GlobalScope`** anywhere (`[DATA-05/ANTI-06]`).
- **No hardcoded `Dispatchers.IO` or `Dispatchers.Default`** outside `di/` (`[DATA-04/ANTI-06]`); inject `@IoDispatcher`, `@DefaultDispatcher`, or `@ApplicationScope` from `CoroutinesModule`.
- **No public `MutableStateFlow`** (`[ARCH-05/ANTI-03]`); expose read-only `StateFlow`.
- **No one-shot event channels** (`Channel<` or `MutableSharedFlow<`) in `*ViewModel.kt` (`[UI-07/ANTI-04]`); model UI events as state.
- **No `android.content.Context` or `android.view.View` imports** in `*ViewModel.kt` or `data/repository/` (`[UI-03/ANTI-02]`).
- **No `.collectAsState(`** (`[UI-06/ANTI-05]`); always use `collectAsStateWithLifecycle()`.
- Keep `ManagedAppsRoute` (stateful ViewModel binding) separate from `ManagedAppsScreen` (stateless UI).

### 3.3 CLI ↔ Companion Bridge Protocol

1. CLI generates a random 32-byte hex `sessionToken` and a `requestId`.
2. CLI launches `com.quartztech.fastdeploy/.MainActivity` via `adb shell am start` with extras `fastdeploy_action=CONFIRM_INSTALL` and `fastdeploy_token=<sessionToken>`.
3. CLI sets up `adb forward tcp:<ephemeral> tcp:47832` targeting `LocalBridgeServer` bound strictly to `127.0.0.1:47832`.
4. CLI polls `GET /health` until ready, then sends `POST /v1/requests` with header `X-FastDeploy-Token: <sessionToken>` and APK metadata (`packageName`, `appLabel`, `versionName`, `versionCode`, `fileSizeBytes`, `sha256`, `hostName`, `timeoutSeconds`).
5. CLI polls `GET /v1/requests/{requestId}/status` until `approved`, `denied`, or `cancelled` (or sends `POST /v1/requests/{requestId}/cancel` on timeout).
6. Upon `approved`, CLI executes `adb install`, sends best-effort `POST /v1/requests/{requestId}/complete` so the Companion App records history in Room, and removes the ADB port forward on disposal.

---

## 4. Building, Testing & Auditing

### Prerequisites
- Windows 10/11 (x64)
- .NET 10 SDK
- JDK 21 (auto-detected via `FASTDEPLOY_JDK21`, `%USERPROFILE%\.gradle\jdks\*21*`, or `JAVA_HOME`)
- Android SDK (`ANDROID_HOME` / `ANDROID_SDK_ROOT` / `%LOCALAPPDATA%\Android\Sdk`) with `platforms;android-35` and `build-tools;35.0.0`
- Inno Setup 6 (`ISCC.exe`) for installer packaging (optional if using `-SkipInstaller`)

### Common Commands (PowerShell)

```powershell
# Full pipeline: C# tests + CLI publish + Android self-audit + Android unit tests + R8 APK + Inno Setup installer
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Build without Inno Setup installer
powershell -ExecutionPolicy Bypass -File .\build.ps1 -SkipInstaller

# Run all C# test suites (Unit, CLI, and Architecture tests)
dotnet test .\cli\FastDeploy.sln --configuration Release

# Run Android JVM unit tests only
Push-Location .\android; .\gradlew.bat --no-daemon testDebugUnitTest; Pop-Location
```

---

## 5. Versioning, CI & Releases

- **Canonical Version:** Stored in the root `VERSION` file (`MAJOR.MINOR.PATCH`).
- **Default/Fallback Version Locations:** When bumping the version, update `VERSION` and keep defaults in sync across:
  - `cli/src/FastDeploy.Domain/FastDeploy.Domain.csproj`
  - `cli/src/FastDeploy.Application/FastDeploy.Application.csproj`
  - `cli/src/FastDeploy.Infrastructure/FastDeploy.Infrastructure.csproj`
  - `cli/src/FastDeploy.Cli/FastDeploy.Cli.csproj` (`Version`, `AssemblyVersion`, `FileVersion`)
  - `cli/src/FastDeploy.Cli/Commands/CommandTreeBuilder.cs`
  - `cli/src/FastDeploy.Infrastructure/Environment/CompanionApkLocator.cs`
  - `android/app/build.gradle.kts` (`propVersionName` default)
  - `android/app/src/main/java/com/quartztech/fastdeploy/data/source/bridge/LocalBridgeServer.kt` (`appVersion` default)
  - `installer/fastdeploy.iss` (`AppVersion` default)
  - `build.ps1` (fallback version when `VERSION` is missing)
  - `README.md` (build output examples)
- **CI Workflow (`.github/workflows/ci-release.yml`):**
  - Triggers on pushes and PRs to `main` touching `VERSION`, `build.ps1`, `cli/**`, `android/**`, `installer/**`, or `.github/workflows/ci-release.yml`.
  - Runs `.\build.ps1 -Version <VERSION>` on `windows-latest` and uploads `artifacts/*`.
  - On push to `main`, the `auto-tag` job creates and pushes an annotated git tag `v<VERSION>` if `VERSION` is strictly greater than the highest existing `v*` tag (does not auto-create a GitHub Release).
  - Android release signing uses `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`, and `ANDROID_KEY_PASSWORD` secrets when present, falling back to debug signing locally.

---

## 6. Agent Working Guidelines

- **Verify before finishing:** Run `dotnet test .\cli\FastDeploy.sln --configuration Release` after any C# change, and run Android unit tests plus the `build.ps1` self-audit after any Kotlin/Android change.
- **Respect architecture tests:** Never bypass `FastDeploy.ArchitectureTests` or `Invoke-AndroidArchitectureSelfAudit`; fix the dependency or pattern instead.
- **Preserve CLI JSON contracts:** Never write human-readable diagnostics to `stdout` when `--json` is active; keep error shapes and POSIX exit codes consistent with `CleanCliInvocationTests`.
- **Keep build outputs clean:** Do not commit `.pdb` files, `staging/`, `artifacts/`, or `plans/`.
- **License:** GNU AGPL-3.0, Copyright Shashank Agrahari (`doc-shashank`) 2026-27.
