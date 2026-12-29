# FastDeploy (`fast-deploy-android`)

## What Does This Repository Do?

**FastDeploy** lets developers and AI coding agents wirelessly deploy Android applications (`.apk` files) from a Windows computer to specific Android devices over Wi-Fi—with a human-in-the-loop safety check on the phone.

Instead of manually looking up changing Wireless Debugging IP addresses and ports or typing raw `adb` commands every time you want to test a build, FastDeploy pairs two small components:

1. **A minimal Windows CLI (`fastdeploy`, written in C# on .NET 10):** You register your Android devices once under simple, memorable Device IDs (like `pixel-test`). Whenever you or an AI agent run `fastdeploy deploy --device pixel-test --app .\app.apk`, the CLI automatically finds the phone over Wireless ADB (including discovering updated Android 11+ wireless ports via mDNS), inspects the APK metadata and SHA-256 fingerprint, asks the phone for approval, and installs the app via ADB (which remains exempt from Android's upcoming developer-verification sideloading blocks).
2. **A sleek native Android Companion App (`com.quartztech.fastdeploy`, written in Kotlin with Jetpack Compose):** When a deployment arrives, the app wakes up over an ADB-tunneled localhost bridge and displays an incoming installation confirmation prompt showing the app name, package ID, version, file size, SHA-256 hash, and host PC name. Once you tap **Approve & Install**, the CLI installs the APK and the Companion App tracks every app installed through FastDeploy so you can view install history, launch apps, or uninstall them cleanly from one place.

FastDeploy is packaged with an **Inno Setup** Windows installer so anyone can install it and invoke `fastdeploy` from any folder or agent terminal.

---

## Architecture Overview

- **C# Clean CLI (`cli/`):** Strict 4-layer Clean Architecture (`FastDeploy.Domain` [zero deps] → `FastDeploy.Application` [use-case handlers & ports] → `FastDeploy.Infrastructure` [ADB/JSON/APK/Bridge adapters] → `FastDeploy.Cli` [`.NET Generic Host` + `System.CommandLine 2.0.0`]), verified by `FastDeploy.UnitTests`, in-memory `FastDeploy.CliTests`, and `NetArchTest.Rules` in `FastDeploy.ArchitectureTests`.
- **Android Companion App (`android/`):** Follows Android's Guide to App Architecture with **Hilt DI**, injected `@IoDispatcher`/`@DefaultDispatcher`/`@ApplicationScope`, single-responsibility `internal` DataSources, pure-Kotlin boundary models, SSOT Repositories, a unified `ManagedAppsUiState` with `SharingStarted.WhileSubscribed(5_000)`, `ManagedAppsRoute` + stateless `ManagedAppsScreen` split, R8 minification/shrinking, JVM unit tests, and automated architectural self-audit checks in `build.ps1`.

---

## Prerequisites

- **Windows 10/11 (x64)**
- **.NET 10 Runtime** (or .NET 10 SDK)
- **Android Platform Tools (`adb`)** on `PATH` (or passed via `--adb-path`)
- **Android 8.0+ (API 26+)** device with Wireless Debugging (Android 11+) or ADB over TCP/IP enabled

---

## CLI Quick Reference

Global options available on every command: `--json` (machine-readable output), `--silent` (suppress non-essential diagnostics), and `--adb-path <path>`.

### Manage Registered Devices
```powershell
# Android 11+ Wireless Debugging (pair once, auto-discovers port & installs Companion App)
fastdeploy device register pixel7 --pair 192.168.1.42:41987 --code 123456

# Connect to an already-paired / static TCP/IP device
fastdeploy device register pixel7 --host 192.168.1.42:5555

# List registered devices & live reachability
fastdeploy device list --json

# Remove a registered device
fastdeploy device remove pixel7
```

### Deploy an APK & Diagnose Environment
```powershell
fastdeploy deploy --device pixel7 --app .\app-debug.apk --json
fastdeploy deploy --device pixel7 --app .\app-debug.apk --timeout 90 --allow-downgrade --launch
fastdeploy doctor --json
```

### POSIX Exit Codes & Stream Discipline (For Agents & Scripts)
Primary results are written strictly to `stdout`; all errors are written to `stderr` (as structured JSON with `error.code` when `--json` is passed):

| Code | `ErrorType` | Representative `error.code` Values |
|---|---|---|
| `0` | Success | — |
| `1` | `Failure` / General | `Adb.Unavailable`, `Adb.CommandFailed`, `Bridge.Error` |
| `2` | `Validation` | `Device.InvalidId`, `Device.PairingCodeRequired`, `Apk.NotFound`, `Apk.InvalidManifest`, `Deploy.InvalidTimeout` |
| `3` | `NotFound` | `Device.NotFound`, `Companion.NotInstalled` |
| `4` | `Conflict` | `Device.AlreadyRegistered`, `Device.Offline`, `Device.AmbiguousDiscovery`, `Deploy.ApprovalTimeout` |
| `5` | `Unauthorized` / `Forbidden` | `Deploy.RejectedByUser` |

---

## Building Locally

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This runs all C# test suites (including `NetArchTest.Rules`), runs the Android architectural self-audit and JVM unit tests, compiles the R8-minified Companion APK (`com.quartztech.fastdeploy` v`0.0.1`), publishes the framework-dependent `.NET 10` CLI (`v0.0.1`), and builds `artifacts\FastDeploySetup-0.0.1.exe`.

---

## License & Copyright

Copyright Shashank Agrahari (doc-shashank) 2026-27

This program is free software: you can redistribute it and/or modify it under the terms of the **GNU Affero General Public License v3.0** as published by the Free Software Foundation. See [LICENSE](LICENSE) for the full license text.
