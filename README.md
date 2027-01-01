# IDM Clone (.NET 8 WPF + Chrome/Edge Extension)

A clean-room Windows desktop download manager inspired by Internet Download Manager (IDM Classic Modernized), built with **.NET 8 WPF**, **SQLite**, a **multi-segment HTTP/HLS download engine**, and a **Manifest V3 Chrome/Edge extension + Native Messaging Host**.

## Key Features
- **Multi-Segment HTTP Engine (`IdmClone.Core`)**:
  - Up to 16 parallel connections per file using HTTP `Range` requests.
  - **Dynamic Segment Splitting**: When a connection finishes early, it splits the largest remaining active segment at its midpoint — just like IDM.
  - **Pause & Resume**: Persists partial `.tmp` segments and byte offsets in SQLite (`%LOCALAPPDATA%\IdmClone\idmclone.db`).
  - **Speed Limiter**: Global and per-download token-bucket rate limiting adjustable live while downloading.
  - **HLS Video Stream Support**: Automatically detects `.m3u8` playlists, downloads segments concurrently, and muxes into `.mp4` via `ffmpeg` (with binary `.ts` fallback).
- **IDM Classic Modernized Desktop UI (`IdmClone.App`)**:
  - High-contrast Light & Dark themes (`ThemeManager` + full `ControlStyles` + Windows dark title bar), Vietnamese (`vi`) / English (`en`) live switching, custom multi-resolution app & tray icon, and **Start with Windows** option.
  - `PerMonitorV2` DPI auto-scaling, persisted window size/position, proportional columns, left category tree with icons, and **Download Progress** window with IDM-style **Hide/Show details** toggle + live `SegmentProgressBar`.
- **Browser Integration (`extension/` + `IdmClone.NativeHost`)**:
  - Intercepts downloads via `chrome.downloads.onCreated` (passing URL, `Referer`, `User-Agent`, and `Cookie` headers).
  - Sniffs video/audio/HLS streams via `chrome.webRequest.onHeadersReceived` and injects a floating **"⬇ Download this video"** button.
  - Communicates over **Native Messaging** (`com.idmclone.host`, auto-launching the desktop app if closed) with automatic fallback to the authenticated Local HTTP Bridge (`http://127.0.0.1:19742`).

## Project Structure
- `src/IdmClone.Core` — Models, HTTP metadata prober, multi-segment & HLS engines, SQLite persistence, DownloadManager, LocalBridgeServer, NativeHostInstaller.
- `src/IdmClone.NativeHost` — Chrome/Edge stdio Native Messaging Host (`--register <extId>` or stdio framing).
- `src/IdmClone.App` — .NET 8 WPF desktop application.
- `extension/` — Chrome & Edge Manifest V3 browser extension.
- `tests/IdmClone.Core.Tests` — Real HTTP, SQLite, throttling, pause/resume, and bridge integration tests.

## Build & Run
> Note: Ensure `.NET 8 SDK` (and WindowsDesktop runtime) is installed. If installed user-locally in `%LOCALAPPDATA%\Microsoft\dotnet`, use `run-idm-clone.cmd` or set `DOTNET_ROOT`:

```powershell
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"
& $dotnet build IdmClone.sln
& $dotnet test IdmClone.sln --no-build
```

Run the desktop app:
```cmd
run-idm-clone.cmd
```

## Release Packaging (Portable ZIP + Windows Setup EXE)
Every time you edit the app, run:
```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```
This runs tests, publishes a self-contained `win-x64` build (no .NET runtime pre-install required), and outputs to `dist/`:
- `dist/IdmClone-v<version>-win-x64-portable.exe` — Single standalone portable `.exe` (includes .NET 8 runtime, WPF UI, built-in Native Messaging stdio mode, and embedded `extension/`).
- `dist/IdmClone-v<version>-win-x64-setup.exe` — Windows installer (built with Inno Setup 6, supports Desktop shortcut, optional Start with Windows, and auto-registers Chrome/Edge Native Messaging).

## Browser Extension Setup (Chrome / Edge) — 1-Step Auto-Registered!
1. Open `chrome://extensions` (or `edge://extensions`) and enable **Developer mode**.
2. In **IDM Clone** -> **Options** -> **Browser Integration**, click **Open Extension Folder**, then drag & drop the `extension` folder onto the browser extensions page (or use **Load unpacked**).
   - Because `extension/manifest.json` pins a deterministic `"key"` (`kgakekdkkigdnfpdmdpmiieocibgpocn`), **IDM Clone** (and the Windows Setup installer) automatically registers the Native Messaging Host for Chrome & Edge — no manual ID or token copy-paste needed!

## FFmpeg for HLS (`.m3u8`) Videos
- **Zero-config**: Automatically detects `ffmpeg.exe` in the app folder, `tools\`, `%LOCALAPPDATA%\IdmClone\tools\`, or `PATH` (and falls back to `.ts` if absent).
- **1-click install**: In **Options -> General**, click **Auto-download FFmpeg** to download & extract `ffmpeg.exe` directly into `%LOCALAPPDATA%\IdmClone\tools\ffmpeg.exe`.
