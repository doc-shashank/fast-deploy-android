# FastDeploy (`fast-deploy-android`)

## What Does This Repository Do?

**FastDeploy** lets developers and AI coding agents wirelessly deploy Android applications (`.apk` files) from a Windows computer to specific Android devices over Wi-Fi—with a human-in-the-loop safety check on the phone.

Instead of manually looking up changing Wireless Debugging IP addresses and ports or typing raw `adb` commands every time you want to test a build, FastDeploy pairs two small components:

1. **A minimal Windows CLI (`fastdeploy`, written in C# on .NET 10):** You register your Android devices once under simple, memorable Device IDs (like `pixel-test`). Whenever you or an AI agent run `fastdeploy deploy --device pixel-test --app .\app.apk`, the CLI automatically finds the phone over Wireless ADB (including discovering updated Android 11+ wireless ports via mDNS), inspects the APK metadata and SHA-256 fingerprint, asks the phone for approval, and installs the app via ADB (which remains exempt from Android's upcoming developer-verification sideloading blocks).
2. **A sleek native Android Companion App (`com.quartztech.fastdeploy`, written in Kotlin with Jetpack Compose):** When a deployment arrives, the app wakes up over an ADB-tunneled localhost bridge and displays an incoming installation confirmation prompt showing the app name, package ID, version, file size, SHA-256 hash, and host PC name. Once you tap **Approve & Install**, the CLI installs the APK and the Companion App tracks every app installed through FastDeploy so you can view install history, launch apps, or uninstall them cleanly from one place.

FastDeploy is packaged with an **Inno Setup** Windows installer so anyone can install it and invoke `fastdeploy` from any folder or agent terminal.

---

## Features

- **Agent-First Minimal CLI (`v0.0.1`):** Non-interactive commands, deterministic `--json` output, configurable `--timeout`, and semantic exit codes (`0`–`7`).
- **Wireless ADB + mDNS Auto-Discovery:** Supports Android 11+ Wireless Debugging pairing (`adb pair`), automatic port resolution via `adb mdns services`, and legacy static `ip:port` (`adb tcpip 5555`).
- **Zero-Exposure Approval Bridge:** Communicates strictly over `adb forward` to `127.0.0.1:47832` authenticated with a per-deploy random 32-byte token—no always-on background service and no open LAN ports.
- **Sleek Jetpack Compose Companion App (`v0.0.1`):** Material 3 dark-first UI showing all FastDeploy-managed apps with live install status, Launch, Uninstall, and per-app deploy audit history.
- **Inno Setup Windows Installer:** Framework-dependent `.NET 10` CLI + bundled Companion APK, automatically added to `PATH`.

---

## Prerequisites

- **Windows 10/11 (x64)**
- **.NET 10 Runtime** (or .NET 10 SDK)
- **Android Platform Tools (`adb`)** on `PATH` (or passed via `--adb-path`)
- **Android 8.0+ (API 26+)** device with Wireless Debugging (Android 11+) or ADB over TCP/IP enabled

---

## CLI Quick Reference

### Register a Device
```powershell
# Android 11+ Wireless Debugging (pair once, auto-discovers port & installs Companion App)
fastdeploy register pixel7 --pair 192.168.1.42:41987 --code 123456

# Connect to an already-paired / static TCP/IP device
fastdeploy register pixel7 --host 192.168.1.42:5555
```

### Deploy an APK
```powershell
fastdeploy deploy --device pixel7 --app .\app-debug.apk --json
fastdeploy deploy --device pixel7 --app .\app-debug.apk --timeout 90 --allow-downgrade --launch
```

### List, Remove, and Diagnose
```powershell
fastdeploy list --json
fastdeploy remove pixel7
fastdeploy doctor --json
```

### Semantic Exit Codes (For Agents & Scripts)
| Code | Meaning |
|---|---|
| `0` | Success |
| `1` | Unexpected error |
| `2` | Installation denied by user on device |
| `3` | Approval request timed out |
| `4` | Device not registered or unreachable |
| `5` | `adb` missing or ADB command failed |
| `6` | Invalid arguments or missing/corrupt APK |
| `7` | FastDeploy Companion App not installed on device |

---

## Building Locally

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This runs all C# and Android unit tests, compiles the Companion APK (`com.quartztech.fastdeploy` v`0.0.1`), publishes the framework-dependent `.NET 10` CLI (`v0.0.1`), and compiles the Inno Setup installer into `artifacts\FastDeploySetup-0.0.1.exe`.

---

## License & Copyright

Copyright Shashank Agrahari (doc-shashank) 2026-27

This program is free software: you can redistribute it and/or modify it under the terms of the **GNU Affero General Public License v3.0** as published by the Free Software Foundation. See [LICENSE](LICENSE) for the full license text.
