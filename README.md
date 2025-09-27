# TrayIP

![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)
![C%23](https://img.shields.io/badge/C%23-★-239120)
![WinForms](https://img.shields.io/badge/WinForms-UI-0078D4)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

[![Release](https://img.shields.io/github/v/release/jjakub-cz/trayip)](https://github.com/jjakub-cz/trayip/releases)
[![Downloads](https://img.shields.io/github/downloads/jjakub-cz/trayip/total)](https://github.com/jjakub-cz/trayip/releases)


A tiny Windows tray utility that shows your **public IP address**.

- **Repository:** https://github.com/jjakub-cz/trayip  
- **License:** MIT  
- **OS:** Windows 10/11  
- **UI:** System tray only

## Quick preview
![TrayIP demo](docs/trayip-demo.gif)

## Features
- Lightweight tray icon
- Show current public IP (context menu & tooltip)
- Optional: copy IP to clipboard
- Optional: fallback and timeout notifications
- Option to run at startup

## Tech stack
- C# / .NET 8
- WinForms (system tray app)
- Single-file, self-contained publish

## Download
Grab the latest build from **[Releases](https://github.com/jjakub-cz/trayip/releases)**.

> Windows SmartScreen may warn about an unknown publisher if the binary is not code-signed.

## Usage
1. Run `TrayIP.exe`.  
2. Find the icon in the system tray (you may need to expand the tray).  
3. Right-click for the context menu:
   - **Show IP**
   - **Refresh**
   - **Copy to Clipboard** (if enabled)
   - **About**
   - **Exit**

## Privacy
TrayIP does **not** collect personal data and has **no telemetry**.  
It only makes a simple HTTP request to a public IP endpoint to resolve your address.

## Build (Developer)
- .NET 8 (`net8.0-windows`)
- WinForms
- Recommended: **do not enable trimming** for WinForms apps.

### Quick build
```bash
dotnet restore
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false
```

### Build with PowerShell script
There is handy PowerShell script located at `./build/script.ps1` that should handle all that is needed for building this project.

## Disclaimer

This software is provided "AS IS", without warranties of any kind. Use at your own risk.

