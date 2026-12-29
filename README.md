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

### For Humans: Pair & Deploy in Seconds

#### 1. Instant Wireless QR Pairing (Android 11+, Recommended)
```powershell
fastdeploy device register pixel7 --qr
```
- Opens a local web page (`http://127.0.0.1:<port>`) displaying a high-contrast QR code with live pairing status **and** prints a compact QR code in your terminal.
- On your phone: open **Settings → Developer Options → Wireless Debugging → Pair device with QR code** (or tap **Pair with PC** inside the FastDeploy Companion App to jump straight to Developer Options) and scan.
- FastDeploy automatically pairs, discovers the active Wireless Debugging port via mDNS, connects, installs the Companion App, and saves `pixel7`.
- Optional: `--timeout <15-600>` (default `120` seconds), `--force` (overwrite existing alias), `--no-companion`. Note: `--qr` cannot be combined with `--host`, `--pair`, or `--code`.

#### 2. USB-to-Wireless TCP/IP Setup (Android 8+ & Mobile Hotspot)
```powershell
# Plug phone in briefly via USB, connect PC to phone's hotspot (or same Wi-Fi), then run:
fastdeploy device register pixel7 --tcpip

# Optional custom port or explicit IP override:
fastdeploy device register pixel7 --tcpip --port 5555 --host 192.168.43.1
```
- Automatically enables `adb tcpip` on the USB-connected phone, detects its Wi-Fi or Mobile Hotspot IP address, connects wirelessly, installs the Companion App, and saves `pixel7`. You can unplug USB immediately after registration.

#### 3. Manual Pairing / Static TCP/IP & Device Management
```powershell
# Android 11+ Wireless Debugging with 6-digit pairing code
fastdeploy device register pixel7 --pair 192.168.1.42:41987 --code 123456

# Connect to an already-paired / static TCP/IP device
fastdeploy device register pixel7 --host 192.168.1.42:5555

# List registered devices & live reachability
fastdeploy device list

# Remove a registered device
fastdeploy device remove pixel7
```

#### 4. Deploy, Uninstall, Logcat & Diagnostics
```powershell
fastdeploy deploy --device pixel7 --app .\app-debug.apk
fastdeploy deploy --device pixel7 --app .\app-debug.apk --timeout 90 --allow-downgrade --launch
fastdeploy uninstall --device pixel7 --package com.example.app [--keep-data]
fastdeploy logcat --device pixel7 --package com.example.app [--level W] [--clear]
fastdeploy logcat --device pixel7 --package com.example.app --lines 100 --json
fastdeploy doctor
```
- **Configurable On-Device Approvals:** Open the FastDeploy Companion App settings (gear icon) to toggle **"Require approval for uninstalls"** (default ON) and **"Require approval for logcat"** (default OFF). App installations always require on-device approval.

---

### For AI Coding Agents (Structured CLI Contract)

FastDeploy is designed to be called directly by AI agents in non-interactive terminals:

1. **Always pass `--json`**: Primary results are written strictly to `stdout` as a single JSON object; all errors are written to `stderr` as structured JSON (`{ "error": { "code": "...", "message": "..." }, "exitCode": N }`).
2. **QR Pairing in `--json` Mode**: Running `fastdeploy device register <id> --qr --timeout 120 --json` opens the local browser QR page for the human to scan while keeping `stdout` completely clean until the final JSON registration payload is emitted.
3. **Recommended Agent Loop**:
   ```powershell
   # 1. Verify ADB and environment readiness
   fastdeploy doctor --json

   # 2. Discover already-registered devices
   fastdeploy device list --json

   # 3. If no target device is registered, trigger QR pairing for the human to scan
   fastdeploy device register pixel7 --qr --timeout 120 --json

   # 4. Deploy APK (human taps "Approve & Install" on the phone)
   fastdeploy deploy --device pixel7 --app .\app-debug.apk --json
   ```

#### POSIX Exit Codes

| Code | `ErrorType` | Representative `error.code` Values |
|---|---|---|
| `0` | Success | — |
| `1` | `Failure` / General | `Adb.Unavailable`, `Adb.CommandFailed`, `Bridge.Error`, `Device.QrPairingUnavailable` |
| `2` | `Validation` | `Device.InvalidId`, `Device.PairingCodeRequired`, `Device.ConflictingOptions`, `Device.InvalidQrTimeout`, `Apk.NotFound`, `Apk.InvalidManifest`, `Deploy.InvalidTimeout` |
| `3` | `NotFound` | `Device.NotFound`, `Companion.NotInstalled` |
| `4` | `Conflict` | `Device.AlreadyRegistered`, `Device.Offline`, `Device.AmbiguousDiscovery`, `Device.QrPairingTimeout`, `Deploy.ApprovalTimeout` |
| `5` | `Unauthorized` / `Forbidden` | `Deploy.RejectedByUser` |

---

## Building Locally

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This runs all C# test suites (including `NetArchTest.Rules`), runs the Android architectural self-audit and JVM unit tests, compiles the R8-minified Companion APK (`com.quartztech.fastdeploy` v`0.0.4`), publishes the framework-dependent `.NET 10` CLI (`v0.0.4`), and builds `artifacts\fast-deploy-v0.0.4-setup.exe`.

---

## License & Copyright

Copyright Shashank Agrahari (doc-shashank) 2026-27

This program is free software: you can redistribute it and/or modify it under the terms of the **GNU Affero General Public License v3.0** as published by the Free Software Foundation. See [LICENSE](LICENSE) for the full license text.
