# IDM Clone — Change Notes & Quick-Resume Snapshot

## Quick-Resume Snapshot
- **Status**: **ACTIVE EDITION: Standard C# WPF Edition V2.0.17** Complete & Live-Verified (`dist/`, 77/77 tests, disabled Maximize and enforced always-on-top on `DownloadInfoWindow` for captured links in both visible and tray modes). *(Standing User Directive: chỉ làm việc với bản C# WPF, bỏ qua `rust-idm/` / `dist-rust/`, **luôn nâng version (`-Bump patch|minor|major`) + build lại `dist/` + tự động commit/push Git & GitHub Release mỗi khi có thay đổi code**.)*
- **Git Branch / Context**: Initial `master`/`main` repository in `d:\IDM clone`.
- **Toolchain Note**:
  - **C# (.NET 8 — Active)**: `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` (8.0.428). Persistence at `%LOCALAPPDATA%\IdmClone\idmclone.db`.
  - **Rust (Frozen at v1.0.5 — Skip per user directive)**: `rust-idm/` & `dist-rust/`.
- **Verified Build & Test Commands**:
  - C# Build/Test/Packager (Mandatory after every C# edit; bump `<Version>` in `IdmClone.App.csproj`, `Strings.vi/en.xaml`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs`; `build-release.ps1` auto-syncs `extension/manifest.json`): `powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1` -> `dist/IdmClone-v2.0.5-win-x64-portable.exe` (72,846,860 B) + `dist/IdmClone-v2.0.5-win-x64-setup.exe` (51,944,911 B)
- **Key Entry Points**:
  - `rust-idm/src/main.rs`, `manager.rs`, `downloader.rs`, `throttler.rs`, `scheduler.rs`, `bridge.rs`, `storage.rs`, `windows_os.rs`, `i18n.rs`, `ui/{app,widgets,icons,theme}.rs`, `vendor/epaint/` — Pure native Rust multi-segment HTTP (up to 16 conns) + HLS + token-bucket throttler + Scheduler + HTTP/NativeMessaging bridge + 60 FPS `eframe`/`egui` UI with native Win32 GDI TrueType bytecode-hinted font rasterization & `tray-icon`.
  - `installer/IdmCloneRust.iss` & `scripts/build-rust-release.ps1` — Rust single-EXE portable & Inno Setup packager (`dist-rust/`, leaves `dist/` and C# intact).
  - `scripts/build-release.ps1` & `installer/IdmClone.iss` — C# release packager (`dist/IdmClone-v2.0.5-win-x64-portable.exe` & `setup.exe`).
  - `src/IdmClone.Core/...`, `src/IdmClone.App/...`, `extension/...` — Original C# WPF solution & MV3 browser extension.
- **Critical Technical Invariants / Gotchas**:
  - **Zero-Touch C# Isolation**: Rust edition stores state in `%LOCALAPPDATA%\IdmCloneRust\` and writes binaries to `dist-rust/`, never touching `dist/`, `src/`, `tests/`, or `%LOCALAPPDATA%\IdmClone\idmclone.db`. Both share the Chrome/Edge bridge protocol on `127.0.0.1:19742` (`%LOCALAPPDATA%\IdmClone\bridge.json`). Run one edition at a time on port `19742`.
  - **Rust `--minimized` / Close-to-Tray Zero CPU (`WS_EX_TOOLWINDOW` off-screen parking)**: In `eframe 0.31`/`winit` on Windows, calling `ViewportCommand::Visible(false)` (`SW_HIDE`) emits `Focused(false)` -> `RepaintNext` -> `ControlFlow::Poll` + `InvalidateRect` on a hidden window that never receives `WM_PAINT`, burning 1 full CPU core (~12.6%). Instead, `windows_os::hide_window_to_tray_by_title()` parks the window off-screen at `(-20000, -20000)` with `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` (no taskbar, no Alt+Tab, `WS_VISIBLE` preserved so `WM_PAINT` completes and returns to `ControlFlow::Wait` at **0% CPU**), and `show_window_by_title()` restores `WS_EX_APPWINDOW` + saved coordinates.
  - **Rust Win32 GDI TrueType Hinting (`rust-idm/vendor/epaint`) & Theme Lock**: On 96 DPI (`1.0x`) displays, stock `ab_glyph` lacks TrueType bytecode hinting and blurs horizontal/vertical stems across 2 rows. `[patch.crates-io] epaint = { path = "vendor/epaint" }` rasterizes `"win_ui"` (`"Segoe UI Semilight"` weight 350, fallback `"Segoe UI"`) and `"win_mono"` (`"Consolas"`) via native `gdi32.dll!GetGlyphOutlineW(..., GGO_GRAY8_BITMAP)` after undoing `fonts.rs` `font_scaling` (`true_em_px * 0.90` -> `-12px` = `9pt`) with `gamma = 0.58` in `vendor/epaint/src/image.rs`, yielding `68%–80%` grid-fitted 1px stems. Always keep `ctx.set_theme(Theme::Dark / Theme::Light)` + `ctx.set_visuals_of(...)` + `ctx.all_styles_mut(...)`.
  - **Single-Row Scaling Toolbar & `960x520` Minimum Frame Lock (Both Editions)**: Both Rust (`with_min_inner_size([960.0, 520.0])` + single-row proportional `ui.horizontal`) and C# (`MinWidth="960" MinHeight="520"` + 14-column proportional `<Grid>` in `MainWindow.xaml`) prevent shrinking below `960x520` and scale all 12 toolbar buttons proportionally across the window width so icons never wrap onto a second row.
  - **Single-Source Rust Versioning**: Bump `version` in `rust-idm/Cargo.toml` (and default `MyAppVersion` in `installer/IdmCloneRust.iss`) on **every** Rust edit; `build.rs` (PE `FileVersion`/`ProductVersion`), `bridge.rs` (`APP_VERSION`), `main.rs` (`MAIN_WINDOW_TITLE`), StatusBar/Tray/`About`, and `scripts/build-rust-release.ps1` all derive automatically from `Cargo.toml`.
  - **Tokio Safety**: `DownloadManager` uses `tokio::sync::RwLock::blocking_read`/`rt.block_on` from sync callers; scheduler ticker & `try_pump_queue` completion hooks MUST spawn/run on OS threads (`std::thread::spawn`), never directly inside Tokio worker tasks.
  - **Mandatory Packaging**: Use `scripts/build-rust-release.ps1` after any Rust edit and `scripts/build-release.ps1` after any C# edit.
  - `bridge.json` and `com.idmclone.host.json` MUST remain UTF-8 without BOM.

---

## Chronological Change Log

### 2027-01-03 — C# Edition V2.0.17 (Disable Maximize & Always-on-Top for DownloadInfoWindow)
- **Files Touched**:
  - `src/IdmClone.App/Views/DownloadInfoWindow.xaml`, `src/IdmClone.App/Views/DownloadInfoWindow.xaml.cs` — Changed `ResizeMode="CanResizeWithGrip"` to `ResizeMode="NoResize"`, set `Topmost="True"`, added `x:Name="CancelBtn"`, and enforced `Topmost = true; Activate();` on `Loaded`.
  - `src/IdmClone.App/MainWindow.xaml.cs` — Always initialized `DownloadInfoWindow.Topmost = true` in `ShowDownloadInfoDialog` (whether `MainWindow` is visible behind a browser or hidden in tray).
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `src/IdmClone.App/Localization/Strings.{vi,en}.xaml`, `extension/manifest.json` — Bumped version to **`2.0.17`**.
- **Why / Root Cause**: `DownloadInfoWindow` used `ResizeMode="CanResizeWithGrip"` (allowing maximize/resize) and `ShowDownloadInfoDialog` only set `Topmost = true` when `!IsVisible`, causing captured link popups to open behind Chrome/Edge whenever `MainWindow` was open.
- **Verification**:
  - `scripts/build-release.ps1`: **77/77** Release tests passed (`0 warnings`), built `IdmClone-v2.0.17-win-x64-portable.exe` (`69.5 MB`), `IdmClone-v2.0.17-win-x64-setup.exe` (`49.56 MB`), `IdmClone-v2.0.17-win-x64-setup-patch.zip` (`0.35 MB`), and `IdmClone-v2.0.16-to-v2.0.17-win-x64-portable.binpatch` (`0.2 MB`); auto-updated `HKCU\...\Run\IdmClone` to `v2.0.17`.
  - Live UIAutomation E2E (`IdmClone-v2.0.17-win-x64-portable.exe`, `$env:DOTNET_ROOT=""`): verified both `VISIBLE_OWNER` and `TRAY_HIDDEN` modes -> `POPUP_TITLE='Download File Info'`, `CAN_MAXIMIZE=False`, `IS_TOPMOST=True`, `AFTER_CANCELBTN_COUNT=0`; relaunched `v2.0.17 --minimized` (`PID 11692`).

### 2027-01-03 — C# Edition V2.0.16 (Fix DownloadCompleteWindow Close Button & Disable Maximize)
- **Files Touched**:
  - `src/IdmClone.App/Views/DownloadCompleteWindow.xaml`, `src/IdmClone.App/Views/DownloadCompleteWindow.xaml.cs` — Changed `ResizeMode="CanResizeWithGrip"` to `ResizeMode="NoResize"` to disable Maximize/resize, added `x:Name="CloseBtn"` and `Click="CloseBtn_Click"` (`=> Close()`) while keeping `IsDefault="True" IsCancel="True"`.
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `src/IdmClone.App/Localization/Strings.{vi,en}.xaml`, `extension/manifest.json` — Bumped version to **`2.0.16`**.
- **Why / Root Cause**: `MainWindow.xaml.cs` opens `DownloadCompleteWindow` modelessly with `dlg.Show()`, where WPF's `IsCancel="True"` does not close the window on button click without a `Click` handler; `ResizeMode="CanResizeWithGrip"` also allowed maximizing the popup.
- **Verification**:
  - `scripts/build-release.ps1`: **77/77** Release tests passed (`0 warnings`), built `IdmClone-v2.0.16-win-x64-portable.exe` (`69.5 MB`), `IdmClone-v2.0.16-win-x64-setup.exe` (`49.55 MB`), `IdmClone-v2.0.16-win-x64-setup-patch.zip` (`0.35 MB`), and `IdmClone-v2.0.15-to-v2.0.16-win-x64-portable.binpatch` (`0.2 MB`); auto-updated `HKCU\...\Run\IdmClone` to `v2.0.16`.
  - Live UIAutomation E2E (`IdmClone-v2.0.16-win-x64-portable.exe`, `$env:DOTNET_ROOT=""`): `BEFORE_COUNT=2` (`Download complete`, `Handle=1117550`), `POPUP_CAN_MAXIMIZE=False`, `CLOSE_BTN_NAME='Close' ENABLED=True`, invoked `CloseBtn` -> `AFTER_COUNT=1` (MainWindow only), `AFTER_CLOSEBTN_COUNT=0`; `idmclone.db` restored cleanly.

### 2027-01-03 — C# Edition V2.0.15 (Fix Vietnamese / Unicode Filename Mojibake)
- **Files Touched**:
  - `src/IdmClone.Core/Engine/HttpMetadataProber.cs` — Upgraded `ExtractFileNameFromContentDisposition` to inspect `HttpContentHeaders` (structured + raw `Content-Disposition` fallback for `filename*=` and `filename=`); added `DecodeFileNameCandidate`, `DecodeRfc2047` (`B`/`Q` encoded-words), `TryFixLatin1Utf8Mojibake` (strict UTF-8 validation preserving genuine Latin-1), RFC 5987 charset-aware percent decoding, and `NormalizationForm.FormC` (NFC) normalization in `SanitizeFileName`.
  - `src/IdmClone.Core/Bridge/LocalBridgeServer.cs` — Forced `Encoding.UTF8` when reading `/capture` request bodies even when `Content-Type: application/json` omits `; charset=utf-8`.
  - `extension/background.js` — Explicitly sent `Content-Type: application/json; charset=utf-8` on HTTP bridge `/capture` requests.
  - `tests/IdmClone.Core.Tests/FileNameDecodingTests.cs` — Added unit tests for real Google Drive Vietnamese/CJK mojibake, valid Unicode & genuine Latin-1 preservation, RFC 5987/2047, NFD→NFC normalization, raw-socket HTTP `ProbeAsync` test, and `LocalBridgeServer` UTF-8 `/capture` test.
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `src/IdmClone.App/Localization/Strings.{vi,en}.xaml`, `extension/manifest.json` — Bumped version to **`2.0.15`**.
- **Why / Root Cause**: Real rows in `%LOCALAPPDATA%\IdmClone\idmclone.db` from `drive.usercontent.google.com` showed Latin-1 mojibake (`Binh LÃ¢m ThiÃªn Háº¡_DefendP.zip` and `ã\x80\x90Tam Quá»\x91c Â· Binh LÃ¢m ThiÃªn Háº¡-Update T6-2026ã\x80\x91.zip`). .NET `SocketsHttpHandler` decodes HTTP response headers as ISO-8859-1, and `HttpMetadataProber` did not repair raw UTF-8 bytes, parse raw `filename*=`/`filename=`, decode RFC 2047, or normalize NFD→NFC; `LocalBridgeServer` also fell back to `HttpListenerRequest.ContentEncoding` when no charset was supplied.
- **Verification**:
  - `scripts/build-release.ps1`: **77/77** Release tests passed (`0 warnings`), built `IdmClone-v2.0.15-win-x64-portable.exe` (`69.5 MB`), `IdmClone-v2.0.15-win-x64-setup.exe` (`49.56 MB`), `IdmClone-v2.0.15-win-x64-setup-patch.zip` (`0.35 MB`), and `IdmClone-v2.0.14-to-v2.0.15-win-x64-portable.binpatch` (`0.2 MB`); auto-updated `HKCU\...\Run\IdmClone` to `v2.0.15`.
  - Live E2E (`IdmClone-v2.0.15-win-x64-portable.exe --minimized`, `$env:DOTNET_ROOT=""`): raw-TCP server sent UTF-8 `Content-Disposition: attachment; filename="Binh Lâm Thiên Hạ_Test.zip"` + `/capture` without charset -> `UNICODE_FILE_EXISTS=True`, `SHA256_MATCH=True`, `ACTUAL_NAME=Binh Lâm Thiên Hạ_Test.zip`, `EXT_REPO_VERSION=2.0.15`, `EXT_LOCAL_VERSION=2.0.15`; user's `idmclone.db` restored cleanly.

### 2027-01-02 — C# Edition V2.0.14 (Auto-Sync Windows Startup Path & Verify Exe Existence)
- **Files Touched**:
  - `src/IdmClone.Core/Bridge/StartupManager.cs` — Added `ExtractExecutablePath`, `GetRegisteredExecutablePath`, `IsApprovedInTaskManager`, and `SyncIfEnabled`; updated `IsEnabled()` to verify the registered `.exe` actually exists on disk; guarded `SetStartupApprovedEnabled` with `OperatingSystem.IsWindows()` (zero `CA1416` warnings).
  - `src/IdmClone.App/App.xaml.cs` — Called `StartupManager.SyncIfEnabled(_downloadManager.Settings.StartWithWindows)` on startup so moving/upgrading the versioned portable EXE automatically repairs `HKCU\...\Run\IdmClone` while respecting Task Manager disables.
  - `src/IdmClone.App/Views/OptionsWindow.xaml.cs` — Changed startup checkbox initialization from `StartupManager.IsEnabled() || s.StartWithWindows` to `StartupManager.IsEnabled()` so UI reflects real registry & disk state.
  - `scripts/build-release.ps1` — Auto-refreshes `HKCU\...\Run\IdmClone` when it points to a versioned portable EXE in `dist/` after each release build.
  - `tests/IdmClone.Core.Tests/StartupManagerTests.cs`, `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs` — Added tests covering path parsing, missing-exe detection, stale-path self-healing, Task Manager disable preservation, and clean disable; updated round-trip test to use a real temp file.
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `src/IdmClone.App/Localization/Strings.{vi,en}.xaml`, `extension/manifest.json` — Bumped version to **`2.0.14`**.
- **Why / Root Cause**: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\IdmClone` still pointed to deleted `D:\IDM clone\dist\IdmClone-v2.0.12-win-x64-portable.exe --minimized`, so Windows silently skipped auto-starting IDM Clone after upgrading to `v2.0.13` while Options falsely displayed it as enabled.
- **Verification**:
  - `scripts/build-release.ps1`: **70/70** Release tests passed (`0 warnings`), built `IdmClone-v2.0.14-win-x64-portable.exe` (`69.5 MB`), `IdmClone-v2.0.14-win-x64-setup.exe` (`49.56 MB`), `IdmClone-v2.0.14-win-x64-setup-patch.zip` (`0.35 MB`), and `IdmClone-v2.0.13-to-v2.0.14-win-x64-portable.binpatch` (`0.2 MB`).
  - Live E2E (`IdmClone-v2.0.14-win-x64-portable.exe --minimized`, `$env:DOTNET_ROOT=""`): simulated stale `v2.0.12` Run entry -> launched `v2.0.14` -> `/health` `{"ok":true,"version":"2.0.14","port":19742}` -> `Run\IdmClone` self-healed to `"D:\IDM clone\dist\IdmClone-v2.0.14-win-x64-portable.exe" --minimized`, `TARGET_EXISTS=True`, `STARTUP_APPROVED=02-00-00-00-00-00-00-00-00-00-00-00`.

### 2027-01-01 — C# Edition V2.0.13 (StartupManager Sync with StartupApproved Run)
- **Files Touched**:
  - `src/IdmClone.Core/Bridge/StartupManager.cs` — Synchronized `IsEnabled()` with `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run` (checking disabled bit `0x01`), created the subkey via `CreateSubKey` when enabling (`0x02`), and removed the approval entry when disabling.
- **Verification**: `dotnet test IdmClone.sln` passed (62/62).

### 2027-01-01 — C# Edition V2.0.12 (Progress Bar Sync & HLS Final Retry Error Status)
- **Files Touched**:
  - `src/IdmClone.App/Views/DownloadProgressWindow.xaml.cs`, `src/IdmClone.App/Models/DownloadRowViewModel.cs` — Synced `OverallProgressBar.Value` (`99.99` cap) and main list `ProgressPercent` (`99.9` cap) with `FormatHelper.DisplayProgressPercent` so visual progress bars match displayed percentage text exactly.
  - `src/IdmClone.Core/Engine/HlsDownloader.cs` — Explicitly marked `seg.Status = SegmentStatus.Error` (and updated `RetryCount`/`LastError` + rolled back partial attempt bytes) when the final retry attempt fails before rethrowing.

### 2027-01-01 — C# Edition V2.0.11 (Download Stress Audit, Minor Bug Fixes & Optimizations)
- **Files Touched**:
  - `src/IdmClone.Core/Engine/HlsDownloader.cs` — Fixed potential FFmpeg stdout/stderr pipe deadlock during muxing by draining both streams concurrently with `WaitForExitAsync`; locked `item.Segments` during initialization; added per-segment 15s read stall timeout and 3 automatic retries with backoff.
  - `src/IdmClone.Core/Engine/MultiSegmentDownloader.cs` — Added `try/catch` cleanup in `MergeSegmentsAsync` to remove orphan `*.idm_merging` temp files if merge is cancelled or fails.
  - `src/IdmClone.Core/Manager/DownloadManager.cs` — Fixed `CancellationTokenSource` leak by disposing `cts` in `finally` after removing active runs, with `ObjectDisposedException` guards on cancel paths.
  - `src/IdmClone.App/Helpers/FormatHelper.cs`, `DownloadProgressWindow.xaml.cs`, `MainWindow.xaml.cs` — Added `DisplayProgressPercent` capping incomplete downloads at `99.9%` / `99.99%` so UI never prematurely shows `100.0%` while bytes remain.
  - `tests/IdmClone.Core.Tests/TestHttpServer.cs`, `CoreIntegrationTests.cs` — Added 0-byte file, unknown `Content-Length` (chunked), and 16-connection 8 MB stress tests (62/62 tests pass).

### 2027-01-01 — C# Edition V2.0.10 (Fix Stalled Segment Hang at ~100% / "Receiving Data")
- **Root Cause**: `HttpClient.Timeout` only applies until response headers arrive when using `HttpCompletionOption.ResponseHeadersRead`; `netStream.ReadAsync(...)` had no read timeout, so a stalled/half-open TCP stream near the end of a file stayed stuck forever in `SegmentStatus.Receiving` until manually paused and resumed.
- **Files Touched**:
  - `src/IdmClone.Core/Engine/MultiSegmentDownloader.cs` — Added per-read stall timeout (15s default) and per-request headers timeout (25s) via linked `CancellationTokenSource`, forced fresh TCP connections (`Connection: close`) on retries, reset consecutive failure counter when forward progress was made, lowered `MinSplitRemainingBytes` from 512 KB to 128 KB, unified lock object onto `item.Segments`, and made `DownloadedBytes` + `Completed` status transition atomic.
  - `src/IdmClone.Core/Engine/HttpMetadataProber.cs` — Switched `CreateDefaultHttpClient()` from `HttpClientHandler` to `SocketsHttpHandler` with `ConnectTimeout`, `PooledConnectionIdleTimeout`, `PooledConnectionLifetime`, `MaxConnectionsPerServer = 32`, and active-request keep-alive pings.
  - `tests/IdmClone.Core.Tests/TestHttpServer.cs`, `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs` — Added `StalledTailSegment_AutoRecoversAndMatchesSha256` and `PrematureStreamEof_ResumesRangeAndMatchesSha256` integration tests (59/59 tests pass).

### 2027-01-01 — C# Edition V2.0.9 (Lightweight Patch Updates for Both Setup & Portable Editions)
- **Files Touched**:
  - `src/IdmClone.Core/Update/BinaryDeltaPatcher.cs` — Added pure-C# indexed-anchor + Brotli binary delta patcher (`CreatePatch` / `ApplyPatch`) with strict source & reconstructed-target SHA-256 verification.
  - `src/IdmClone.Core/Update/UpdateModels.cs`, `src/IdmClone.Core/Update/GitHubUpdateService.cs`, `src/IdmClone.NativeHost/Program.cs` — Added `SetupPatchZip` (`*-setup-patch.zip`) and `PortableDeltaPatch` (`*-v<from>-to-v<to>-win-x64-portable.binpatch`) asset classification, selection, `--make-binpatch` CLI mode, and in-place patch apply + fallback logic.
  - `src/IdmClone.App/Views/UpdateWindow.xaml.cs`, `Strings.{vi,en}.xaml` — Added lightweight patch labels, patch-apply progress state, and seamless fallback to full `.exe` if delta base does not match.
  - `scripts/build-release.ps1` — Automatically builds `IdmClone-v<ver>-win-x64-setup-patch.zip` (~1 MB) and `IdmClone-v<prev>-to-v<ver>-win-x64-portable.binpatch` (~1–3 MB) alongside full EXEs.
  - `tests/IdmClone.Core.Tests/GitHubUpdateServiceTests.cs` — Added `BinaryDeltaPatcher` round-trip & corrupt-base tests + patch-selection tests (57/57 tests pass).

### 2027-01-01 — C# Edition V2.0.8 (Auto-Sync Window Title `Loc_AppTitle` Version on Every Build)
- **Files Touched**:
  - `scripts/build-release.ps1` — Added `Loc_AppTitle` auto-sync alongside `Loc_Msg_About`, `LocalBridgeServer.cs`, and `extension/manifest.json`.
  - `src/IdmClone.App/Localization/Strings.{vi,en}.xaml`, `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `extension/manifest.json` — Bumped to **`2.0.8`** so the main window title bar displays `IDM Clone v2.0.8`.

### 2027-01-01 — C# Edition V2.0.7 (Hardcode GitHub Releases Repo `dapo990/idmclone` & Remove Manual URL Input)
- **Files Touched**:
  - `src/IdmClone.Core/Update/GitHubUpdateService.cs`, `src/IdmClone.Core/Models/AppSettings.cs`, `src/IdmClone.App/MainWindow.xaml.cs`, `src/IdmClone.App/Views/OptionsWindow.xaml(.cs)`, `src/IdmClone.App/Views/UpdateWindow.xaml(.cs)` — Hardcoded `DefaultGitHubRepo = "dapo990/idmclone"` and removed manual repository URL input boxes so users click Check for Updates directly.
  - `.gitignore` — Added `dist-rust/`, `rust-idm/target/`, `*.log` for clean GitHub repository pushes.
  - Bumped edition to **`2.0.7`** via `scripts/build-release.ps1 -Bump patch`.

### 2027-01-01 — C# Edition V2.0.6 (GitHub Releases Updater + Auto Version-Bump Rule)
- **Files Touched**:
  - `src/IdmClone.Core/Update/UpdateModels.cs`, `src/IdmClone.Core/Update/GitHubUpdateService.cs`, `src/IdmClone.Core/Models/AppSettings.cs` — Added GitHub Releases update checker (`owner/repo` normalization, SemVer comparison, Setup vs Portable `.exe` selection ignoring Rust assets, optional SHA-256 verification from release notes, in-app download + launcher).
  - `src/IdmClone.App/Views/UpdateWindow.xaml(.cs)`, `src/IdmClone.App/Views/OptionsWindow.xaml(.cs)`, `src/IdmClone.App/MainWindow.xaml(.cs)`, `src/IdmClone.App/Localization/Strings.{vi,en}.xaml` — Added `Options -> Updates` tab, `Help -> Check for Updates...` menu item, non-intrusive top update notification banner + tray balloon on startup, and user-driven `UpdateWindow`.
  - `scripts/build-release.ps1`, `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `extension/manifest.json` — Added `-Bump patch|minor|major` support + automatic version sync across `LocalBridgeServer.cs`, `Strings.vi/en.xaml`, and `extension/manifest.json`, and bumped edition to **`2.0.6`**.
  - `tests/IdmClone.Core.Tests/GitHubUpdateServiceTests.cs` — Added 20 unit & HTTP end-to-end tests (56/56 total tests passing).

### 2026-12-18 — C# Edition V2.0.5 (Persistent & Live Two-Way Synchronized Completion Options Across Progress Window & Main Options)
- **Files Touched**:
  - `src/IdmClone.Core/Models/AppSettings.cs`, `src/IdmClone.Core/Models/DownloadItem.cs`, `src/IdmClone.Core/Manager/DownloadManager.cs` — Added persistent completion fields (`OpenFolderOnComplete`, `OpenFileOnComplete`, `ExitAppOnComplete`, `PowerActionOnCompleteEnabled`, `PreferredPowerAction`, `WaitForAllDownloadsBeforePowerAction`, `ForcePowerAction`) to `AppSettings`, initialized every new `DownloadItem` from `Settings`, and added `UpdateCompletionSettings(...)` + `SettingsChanged` event syncing active/queued items and SQLite immediately.
  - `src/IdmClone.App/Views/OptionsWindow.xaml(.cs)`, `src/IdmClone.App/Views/DownloadProgressWindow.xaml(.cs)`, `src/IdmClone.App/MainWindow.xaml.cs` — Added dedicated `"Khi hoàn tất"` / `"Options on completion"` tab to main `OptionsWindow` (`Show download complete dialog`, `Open destination folder`, `Automatically open file`, `Exit IDM Clone`, `Turn off / power action` + dropdown + `Wait until all active downloads finish` + `Force processes to terminate`) and wired real-time two-way `SettingsChanged` sync across `DownloadProgressWindow`, `OptionsWindow`, and `MainWindow` (`Downloads -> When Done` + Minitray `When Done`); prevented `OnManagerDownloadCompleted` from wiping saved `OpenFolderOnComplete`/`OpenFileOnComplete` preferences while safely disarming one-shot PC shutdown/exit after execution.
  - `src/IdmClone.App/Localization/Strings.vi.xaml`, `src/IdmClone.App/Localization/Strings.en.xaml`, `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `extension/manifest.json` — Added `Loc_Prog_OpenFileDone` & `Loc_Opt_TabCompletion` and bumped version to **`2.0.5`**.
  - `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs` — Added `CompletionOptions_PersistAcrossRestarts_AndApplyToSubsequentDownloads`.
- **Why / Root Cause**: User reported `"trong trình tải bấm tick mở khi tải xong, nhưng lần phải tích nửa, thêm các nút tinh chỉnh đó vào option chính và đồng bộ với nhau"`. Previously completion checkboxes only mutated the transient in-memory `DownloadItem` and were reset on `OnManagerDownloadCompleted` / new downloads, and `OptionsWindow` lacked the completion controls.
- **Verification**:
  - `scripts/build-release.ps1`: **36/36** Release tests passed, built strictly 2 latest deliverables in `dist/` (`IdmClone-v2.0.5-win-x64-portable.exe` `72,846,860` B & `IdmClone-v2.0.5-win-x64-setup.exe` `51,944,911` B).
  - Live UIAutomation E2E (`verify-cs-v205.ps1`, `$env:DOTNET_ROOT=""`): verified `PROG1_TOGGLED_FOLDER=On FILE=On` -> `OPTIONS_SYNCED_FROM_PROGRESS_FOLDER=On FILE=On` -> `PROGRESS_REVERSE_SYNCED_FROM_OPTIONS_FILE=Off` -> `NEXT_DOWNLOAD_PERSISTED_FOLDER=On FILE=Off` across full process restart; `idmclone.db` restored intact.

### 2026-12-17 — C# Edition V2.0.4 (Remove Bridge / `127.0.0.1` Settings from Browser Extension Popup & Auto-Sync Extracted Extension)
- **Files Touched**:
  - `extension/popup.html`, `extension/popup.js`, `extension/background.js`, `extension/manifest.json` — Removed the `<details>` `Bridge & Connection Settings` (`Bridge Port`, `Bridge Token`, `Prefer Native Messaging Host`) section and direct `127.0.0.1` fetch from the extension popup, delegating silent desktop status checks to `background.js` (`CHECK_DESKTOP_STATUS`), and bumped extension manifest version to **`2.0.4`**.
  - `src/IdmClone.App/Views/OptionsWindow.xaml`, `src/IdmClone.App/Views/OptionsWindow.xaml.cs`, `src/IdmClone.App/App.xaml.cs` — Collapsed the `Local Bridge & Native Messaging` (`Bridge Port` / `Bridge Token`) rows in `OptionsWindow` and added `OptionsWindow.SyncEmbeddedExtensionToLocalAppData()` on startup so `%LOCALAPPDATA%\IdmClone\extension\` is automatically updated whenever a new Portable EXE launches.
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.App/MainWindow.xaml.cs`, `src/IdmClone.App/Localization/Strings.vi.xaml`, `src/IdmClone.App/Localization/Strings.en.xaml`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `scripts/build-release.ps1` — Bumped version to **`2.0.4`** and taught `build-release.ps1` to auto-sync `extension/manifest.json` `"version"` on every release build.
- **Why / Root Cause**: User reported `"chưa bỏ trên extension"` — `extension/popup.html` (and the stale `v2.0.0` unpacked copy in `%LOCALAPPDATA%\IdmClone\extension\` plus `OptionsWindow` Browser tab) still displayed `Bridge & Connection Settings` (`Bridge Port: 19742`, `Bridge Token`).
- **Verification**:
  - `scripts/build-release.ps1`: **35/35** Release tests passed, built strictly 2 latest deliverables in `dist/` (`IdmClone-v2.0.4-win-x64-portable.exe` `72,844,067` B & `IdmClone-v2.0.4-win-x64-setup.exe` `51,943,463` B).
  - Live standalone test (`verify-cs-v204.ps1`, `$env:DOTNET_ROOT=""`): `CS_PE_VERSION=2.0.4`, `/health` `version="2.0.4"`, `EXTRACTED_EXT_MANIFEST_VERSION=2.0.4`, `EXTENSION_POPUP_BRIDGE_REMOVED=True`, `NATIVE_HOST_CLEAN_EOF_EXIT=0`, `idmclone.db` intact.

### 2026-12-17 — C# Edition V2.0.3 (IDM Delete Confirmation Dialog with Unchecked-by-Default "Also Delete Downloaded File" Option)
- **Files Touched**:
  - `src/IdmClone.App/Views/DeleteConfirmWindow.xaml`, `src/IdmClone.App/Views/DeleteConfirmWindow.xaml.cs` — Created theme-aware Light/Dark IDM delete confirmation dialog with `DeleteFilesCheckBox` (`IsChecked="False"` unchecked by default).
  - `src/IdmClone.App/MainWindow.xaml`, `src/IdmClone.App/MainWindow.xaml.cs` — Wired `DeleteSelected_Click` (Toolbar `Delete`, Menu `File -> Remove Selected`, Context Menu `Remove`), `DeleteCompleted_Click` (`Del Completed`), `DownloadsGrid_PreviewKeyDown` (`Delete` key), and `DeleteWithFile_Click` through `PromptAndDeleteRowsAsync` (`precheckDeleteFile: false` for all list-removal flows; `true` only for explicit `"Delete File from Disk"` context item).
  - `src/IdmClone.App/Localization/Strings.vi.xaml`, `src/IdmClone.App/Localization/Strings.en.xaml`, `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs` — Added VI/EN delete dialog strings (`Loc_Del_*`) and bumped C# edition version to **`2.0.3`**.
  - `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs` — Added `RemoveDownloadAsync_KeepsFileByDefault_AndDeletesFileWhenChecked`.
- **Why / Root Cause**: User requested `"khi xóa danh sách tải thêm tùy chọn xóa file đã tải- mặc định không tích"`. Previously `DeleteSelected_Click` and `DeleteCompleted_Click` silently removed items from the list without offering an optional checkbox to also delete the downloaded file(s) from disk.
- **Verification**:
  - `scripts/build-release.ps1`: **35/35** Release tests passed, built strictly 2 latest deliverables in `dist/` (`IdmClone-v2.0.3-win-x64-portable.exe` `72,844,371` B & `IdmClone-v2.0.3-win-x64-setup.exe` `51,946,100` B).
  - Live UIAutomation E2E (`verify-cs-v203.ps1`, `$env:DOTNET_ROOT=""`): `CS_PE_VERSION=2.0.3`, `/health` `version="2.0.3"`; Scenario 1 verified `SCENARIO1_DEFAULT_CHECKBOX_STATE=Off` and `SCENARIO1_FILE_KEPT_ON_DISK=True`; Scenario 2 verified `SCENARIO2_INITIAL_CHECKBOX_STATE=Off` -> toggled `On` -> `SCENARIO2_FILE_DELETED_FROM_DISK=True`; user's `idmclone.db` (`98,304` B) restored intact.

### 2026-12-17 — C# Edition V2.0.2 (Hide `127.0.0.1` Status Bar Indicator & Focus Exclusively on Standard C# Edition)
- **Files Touched**:
  - `src/IdmClone.App/MainWindow.xaml`, `src/IdmClone.App/MainWindow.xaml.cs` — Removed the right-aligned `BridgeDot` / `StatusBridgeText` (`Bridge: 127.0.0.1:19742`) `StatusBarItem` from the UI status bar so the bottom bar matches original IDM cleanly while `_bridgeServer` continues listening silently on `127.0.0.1:19742` in the background.
  - `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.App/Localization/Strings.vi.xaml`, `src/IdmClone.App/Localization/Strings.en.xaml`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs` — Bumped standard C# edition version to **`2.0.2`**.
- **Why / Root Cause**: User instructed to skip the Rust edition going forward (`"bỏ qua phiên bản rust từ đây chỉ chỉnh sửa bản thường"`) and hide the `127.0.0.1` status bar display (`"ok ẩn đi"`).
- **Verification**:
  - `scripts/build-release.ps1`: **34/34** Release tests passed, built strictly 2 latest deliverables in `dist/` (`IdmClone-v2.0.2-win-x64-portable.exe` `72,842,399` B & `IdmClone-v2.0.2-win-x64-setup.exe` `51,941,891` B).
  - Live standalone test (`verify-cs-v202.ps1`, `$env:DOTNET_ROOT=""`): `CS_PE_VERSION=2.0.2`, `/health` returned `{"ok":true,"version":"2.0.2","port":19742}` (background bridge active), UIAutomation confirmed `STATUSBAR_TEXTS=Downloads: 2 || Active: 0 || Speed: 0 B/sec` and **`STATUSBAR_BRIDGE_HIDDEN=True`**, `idmclone.db` (`98,304` B) intact.

### 2026-12-13 — Rust Edition V1.0.5 & C# Edition V2.0.1 (Native Win32 GDI TrueType Hinting in Rust + Locked `960x520` Single-Row Scaling Toolbar in Both Editions)
- **Files Touched**:
  - `rust-idm/Cargo.toml`, `rust-idm/vendor/epaint/Cargo.toml`, `rust-idm/vendor/epaint/src/text/font.rs`, `rust-idm/vendor/epaint/src/image.rs`, `rust-idm/vendor/epaint/src/tessellator.rs`, `rust-idm/src/ui/theme.rs`, `installer/IdmCloneRust.iss` — Patched `epaint 0.31.1` via `[patch.crates-io]` to rasterize UI glyphs on Windows using **`gdi32.dll!CreateFontW` + `GetTextMetricsW` + `GetGlyphOutlineW(..., GGO_GRAY8_BITMAP)`** (`"Segoe UI Semilight"` weight 350 at authentic `-12px` `9pt` after undoing `fonts.rs` `font_scaling`, `gamma = 0.58`), raising `SharpCoreRatio` from `45–55%` to **`68.5%–76.4%`** on `1680x1050 @ 96 DPI`; bumped Rust edition to **`1.0.5`**.
  - `rust-idm/src/main.rs`, `rust-idm/src/ui/app.rs` — Locked minimum inner size to **`960x520`** (`WM_GETMINMAXINFO ptMinTrackSize = 976x559`), replaced `ui.horizontal_wrapped` with a **single-row proportional `ui.horizontal`** toolbar scaling all 12 buttons smoothly across `avail_tb`, clipped right-aligned `Size` cell, and clamped last column `Mô tả` strictly inside the right border (`EDGE_DARK_TEXT_PX=0`).
  - `src/IdmClone.App/MainWindow.xaml`, `src/IdmClone.App/IdmClone.App.csproj`, `src/IdmClone.App/MainWindow.xaml.cs`, `src/IdmClone.App/Localization/Strings.vi.xaml`, `src/IdmClone.App/Localization/Strings.en.xaml`, `src/IdmClone.Core/Bridge/LocalBridgeServer.cs` — Locked C# `MainWindow` minimum size to **`MinWidth="960" MinHeight="520"`**, replaced toolbar `<WrapPanel>` with a **14-column proportional `<Grid>`** so all 12 icons scale evenly across the window width and never wrap to a 2nd row, and bumped C# edition to **`2.0.1`**.
- **Why / Root Cause**:
  1. User reported `"text vẫn còn mờ(bản rust)"` on a `1680x1050 @ 96 DPI (1.0x)` display: `epaint`'s stock `ab_glyph` rasterizer ignores TrueType bytecode hinting (`fpgm`/`prep`/`glyf`), leaving `9pt` horizontal/vertical strokes split across 2 pixel rows. Calling Windows `gdi32.dll!GetGlyphOutlineW` executes Microsoft's real TrueType bytecode grid-fitter for crisp 1.0px stems.
  2. User requested `"kéo căn chỉnh mà icon k căn chỉnh theo, khóa khung ở mức cố định để icon k nhảy hàng(cả bản thường và bản rust)"`: both editions previously used `WrapPanel` / `horizontal_wrapped` with `MinWidth=740` (`< ~900px` 12-icon row width), causing fixed-width buttons to leave empty space when widened and wrap onto a 2nd row when narrowed.
- **Verification**:
  - OpenGL GPU Visual QA (`v105b_*` & `v105c_*` across `960x520`, `1060x640`, `1440x720`, and Progress dialog): crisp 1px Win32 `9pt` text, single-row proportional toolbar across all 3 widths, and `EDGE_DARK_TEXT_PX=0` on right edge.
  - **Rust `v1.0.5`** (`scripts/build-rust-release.ps1` + `verify-v105.ps1` + `WM_GETMINMAXINFO` check): **7/7** release tests passed (`0 warnings`), built `IdmClone-Rust-v1.0.5-win-x64-portable.exe` (`9,921,024` B) & `IdmClone-Rust-v1.0.5-win-x64-setup.exe` (`5,285,101` B); `PE_FILE_VERSION=1.0.5.0`, `/health` `1.0.5`, `ptMinTrackSize=976x559`, `VISIBLE_RAM_MB=82.9`, **`VISIBLE_IDLE_CPU_PCT=0%`**, **`CLOSED_TO_TRAY_IDLE_CPU_PCT=0%`**, 8-part 4 MiB `DOWNLOAD_SHA256_MATCH=True`.
  - **C# `v2.0.1`** (`scripts/build-release.ps1` + `verify-cs-v201.ps1`): **34/34** tests passed, built `IdmClone-v2.0.1-win-x64-portable.exe` (`72,842,612` B) & `IdmClone-v2.0.1-win-x64-setup.exe` (`51,941,801` B); live UIAutomation verified `700x400` clamps to `960x520` (`DISTINCT_ROW_TOPS=1`), `SPAN` scales smoothly `934px -> 1034px -> 1414px` across `960 -> 1060 -> 1440px` (`DISTINCT_ROW_TOPS=1`), `CS_IDLE_CPU_PCT=0.1%`, `idmclone.db` (`73,728` B) restored intact.

### 2026-12-12 — Rust Edition V1.0.4 (Razor-Sharp `segoeuisl.ttf` Pixel-Snapped Typography & Unified Single-Source Versioning)
- **Files Touched**:
  - `rust-idm/src/ui/theme.rs`, `rust-idm/src/ui/app.rs` — Switched primary UI font from overly thin `segoeuil.ttf` (Light 300) to **`segoeuisl.ttf` (`Segoe UI Semilight`, weight 350)**, upgraded ink contrast (`#06090E` Light / `#F7F9FC` Dark, `#222933` / `#D2D9E4` muted), enforced `round_text_to_pixels = true`, snapped custom `galley`/`text` coordinates to physical pixels (`(v * ppp).round() / ppp`), aligned toolbar/tree/header/segment heights & widths to even integers (eliminating `.5px` bilinear font-atlas blur), and tuned UI text sizes (`12.6–13.8px`).
  - `rust-idm/Cargo.toml`, `rust-idm/build.rs`, `rust-idm/src/bridge.rs`, `rust-idm/src/main.rs`, `installer/IdmCloneRust.iss`, `scripts/build-rust-release.ps1` — Bumped version to **`1.0.4`** and single-sourced `env!("CARGO_PKG_VERSION")` across Windows PE `FileVersion`/`ProductVersion` (`1.0.4.0`, fixing previously hardcoded `1.0.0.0` in `build.rs`), window titlebar (`IDM Clone v1.0.4 - Internet Download Manager`), Status Bar (`v1.0.4 | Bridge: 127.0.0.1:19742`), Tray tooltip, `/health`, `About`, and `build-rust-release.ps1` auto-detection.
- **Why / Root Cause**:
  1. User reported `"text hơi mờ"`: quantitative pixel measurement on `v1.0.3` (`segoeuil.ttf` weight 300 at `11.8–13px` + fractional `1.5px`/`23px`/`25px` row centers + `#1E232A`) showed `MinLum = 50..52` and only `4.8%–6.4%` solid dark core pixels (`95%` washed-out gray pixels). Switching to `segoeuisl.ttf` (weight 350) + `#06090E` + physical-pixel snapping raised solid core stem pixels **~10x** (`SharpCoreRatio = 44.5%–55.2%`, `MinLum = 12`) without the Semibold heaviness/column truncation of `segoeui.ttf` (400).
  2. User asked `"chỉnh sửa sao k tăng version"`: `v1.0.3` had removed the version from the main window title/status bar and `rust-idm/build.rs` still hardcoded PE `FileVersion = 1.0.0.0`.
- **Verification**:
  - OpenGL GPU Visual QA (`v104_semilight_vi.png`, `v104_regular_vi.png`, `v104_dark_en.png`, `v104_progress_vi.png` audited by subagent): **`100% PASS`** for `segoeuisl.ttf` (crisp 1px dark core stems, 100% unclipped columns & Vietnamese diacritics).
  - `scripts/build-rust-release.ps1` + `verify-v104.ps1`: `cargo test --release` **7/7** passed (`0 warnings`), built strictly 2 latest deliverables (`IdmClone-Rust-v1.0.4-win-x64-portable.exe` `9,915,904` B & `IdmClone-Rust-v1.0.4-win-x64-setup.exe` `5,281,723` B), verified `PE_FILE_VERSION=1.0.4.0`, `/health` `version="1.0.4"`, HWND title `"IDM Clone v1.0.4 - Internet Download Manager"`, `VISIBLE_IDLE_CPU_PCT=0.15%`, **`CLOSED_TO_TRAY_IDLE_CPU_PCT=0%`**, 8-part 4 MiB HTTP 206 `DOWNLOAD_SHA256_MATCH=True`, Startup registry updated to `v1.0.4`, and C# `dist/` & `idmclone.db` untouched.

### 2026-12-12 — Rust Edition V1.0.3 (100% Authentic IDM 6.42 Visual Overhaul & 3-Round OpenGL GPU Visual Self-Check)
- **Files Touched**:
  - `rust-idm/Cargo.toml`, `rust-idm/src/bridge.rs`, `rust-idm/src/main.rs`, `installer/IdmCloneRust.iss`, `scripts/build-rust-release.ps1` — Bumped Rust Edition version to **`1.0.3`**, aligned main window title (`"IDM Clone - Internet Download Manager"`), and packaged latest-only `IdmClone-Rust-v1.0.3-win-x64-portable.exe` (`9,911,808` B) & `IdmClone-Rust-v1.0.3-win-x64-setup.exe` (`5,282,136` B) in `dist-rust/`.
  - `rust-idm/src/windows_os.rs`, `rust-idm/src/ui/theme.rs` — Added Win32 `DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE=20)` native dark titlebar sync, locked `egui` theme via `ctx.set_theme(...)` + `ctx.set_visuals_of(...)` + `ctx.all_styles_mut(...)` (preventing `ThemePreference::System` from reverting Dark Mode widgets on Light Windows), and added `row_selected_border` (`#99D1FF` Light / `#3A72A8` Dark).
  - `rust-idm/src/ui/icons.rs`, `rust-idm/src/ui/widgets.rs` — Rebuilt all 12 32x32 multi-layer glossy 3D IDM toolbar vector icons (beveled 12-vertex emerald `+`, 3D glossy spheres with specular glass dome, beveled crimson `X`, 10-tooth blue + 8-tooth silver interlocking gears, 3D analog clock, queue docs with 3D badges, true inward-carved 3D crescent moon polygon + center-fan 5-point gold star, 3D globe, disabled opacity dimming), shaded 3D `TreeFolderIcon`, authentic 5-category icons (WinRAR 3-book stack with gold belt, folded dog-ear doc, beamed music note, Win32 app window, 8-sprocket filmstrip), rounded-square glossy blue app icon, `paint_vertical_gradient`, and smooth 2-quad fade `paint_horizontal_sheen` on Aero green & 8-segment `#F52498`-marked cobalt bars.
  - `rust-idm/src/ui/app.rs` — Upgraded to 5-menu bar (`Tác vụ | Tệp | Tải xuống | Hiển thị | Trợ giúp` / `Tasks | File | Downloads | View | Help`), 4-stop glossy silver-blue 3D toolbar, collapsible Category Tree with `▾`/`▸` triangles + non-zero `(count)` only + `4px` Win32 splitter gutter, DPI-adaptive zero-overflow Win32 ListView DataGrid (2-stop gradient headers, draggable dividers, subtle cell gridlines, `…` `LayoutJob` ellipsis truncation, `#CCE8FF`/`#264F78` row selection), and seamless 0px connected boxed-tab `Download Progress` dialog (bouncing green `↓` arrow with arrowhead, 6-row stats table, Aero bar, Pink+Cobalt `SegmentProgressBar`, bordered 8-row 3-column connection table).
- **Why / Root Cause**: User reported `"rust giao diện chưa giống idm gốc"`. Previous `v1.0.1` used flat basic `egui` shapes/headers/tabs instead of IDM 6.42's glossy 4-stop silver-blue 3D toolbar, 3D multi-layer icons, shaded folder/WinRAR category tree, Win32 ListView gradient headers & gridlines, and connected boxed-tab `Download Progress` layout; Round-1/2 GPU audits also caught `egui` `ThemePreference::System` Dark-Mode reset, 4px boxed-tab seam, flat rectangular sheen blocks, `(0)` tree clutter, DPI horizontal overflow, and exterior-arc crescent triangulation.
- **Verification**:
  - 3-Round OpenGL GPU Visual QA (`v103_r3_light_vi.png`, `v103_r3_dark_en.png`, `v103_r2_progress_light_vi.png`, `v103_r2_progress_dark_vi.png` audited by subagent): **`100% PASS`** across all 5 checklist areas with zero remaining visual defects.
  - `scripts/build-rust-release.ps1`: `cargo test --release` **7/7** passed (`0 warnings`), built `IdmClone-Rust-v1.0.3-win-x64-portable.exe` (`9,911,808` B) & `IdmClone-Rust-v1.0.3-win-x64-setup.exe` (`5,282,136` B).
  - Live `verify-v103.ps1`: `/health` `version: "1.0.3"`, `VISIBLE_RAM_MB=89.2`, **`VISIBLE_IDLE_CPU_PCT=0%`**, `WM_CLOSE` -> `TRAY_PARKED_LEFT=-20000 IS_TOOLWINDOW=True`, **`CLOSED_TO_TRAY_IDLE_CPU_PCT=0%`**, 8-part 4 MiB HTTP 206 `DOWNLOAD_SHA256_MATCH=True PARTIAL_206=8`, 4 browser HKCU keys `True`, `HKCU\...\Run\IdmCloneRust` updated to `v1.0.3`, and C# `dist/` (`72,842,490` / `51,941,646` B) & `idmclone.db` (`73,728` B) verified untouched.

### 2026-12-12 — Rust Edition V1.0.1 (Close-to-Tray 12.6% -> 0% CPU Fix, `segoeuil.ttf` Crisp Font Weight & GPU Visual QA)
- **Files Touched**:
  - `rust-idm/Cargo.toml`, `rust-idm/src/bridge.rs`, `installer/IdmCloneRust.iss`, `scripts/build-rust-release.ps1` — Bumped Rust Edition version to **`1.0.1`** (`IdmClone-Rust-v1.0.1-win-x64-portable.exe` & `IdmClone-Rust-v1.0.1-win-x64-setup.exe`, cleaning older `v1.0.0` from `dist-rust/`).
  - `rust-idm/src/windows_os.rs`, `rust-idm/src/main.rs`, `rust-idm/src/ui/app.rs` — Replaced `ViewportCommand::Visible(false)` (`SW_HIDE`) with `hide_window_to_tray_by_title()` (off-screen `(-20000, -20000)` + `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`), removed idle `1000ms` timer repaints, throttled active animation repaints to `33ms` (0 repaints while parked in tray without popups), filtered `TrayIconEvent::Move` spam, and added `--dump-screenshot <bmp>` (`ViewportCommand::Screenshot`) OpenGL framebuffer exporter.
  - `rust-idm/src/ui/theme.rs`, `rust-idm/src/ui/app.rs` — Switched primary UI font to `C:\Windows\Fonts\segoeuil.ttf` (`Segoe UI Light` weight 300) + `#1E232A` charcoal text (`#107C10` Fluent green, `#E8ECF2` dark-mode text) at `12.5–14px` sizes to counteract `epaint`'s `coverage.powf(0.55)` glyph fattening, and aligned sidebar/dialog status details.
- **Why / Root Cause**:
  1. Live inspection of user's running `v1.0.0` PID `14576` (`CpuPct=12.6%`, `Title=""`) revealed clicking `X` called `SW_HIDE`, triggering Win32 `WM_ACTIVATE(WA_INACTIVE)` -> `Focused(false)` -> `eframe` `RepaintNext` -> `ControlFlow::Poll` + `InvalidateRect` on a `SW_HIDE` window that never received `WM_PAINT`.
  2. `epaint 0.31.1/src/image.rs:311` hardcodes `alpha = coverage.powf(0.55)` (designed for `Ubuntu-Light.ttf` weight 300), inflating Regular `segoeui.ttf` (weight 400) + `#000000` black text into appearing overly bold on Light backgrounds.
- **Verification**:
  - `scripts/build-rust-release.ps1`: `cargo test --release` **7/7** passed (`0 warnings`), produced `IdmClone-Rust-v1.0.1-win-x64-portable.exe` (`9,760,768` B) & `IdmClone-Rust-v1.0.1-win-x64-setup.exe` (`5,248,745` B).
  - OpenGL GPU Visual QA (`gpu_main.png` & `gpu_opts.png` audited by subagent): confirmed crisp single-pixel stems matching native Windows Regular weight, 100% intact stacked Vietnamese diacritics, zero clipping/overlap.
  - Live `verify-v101-cpu-and-font.ps1`: `/health` returned `version: "1.0.1"`, `VISIBLE_IDLE_CPU_PCT=0.34%` (`0%` steady), simulated `WM_CLOSE` (`X` button) -> `TRAY_PARKED_LEFT=-20000 IS_TOOLWINDOW=True`, **`CLOSED_TO_TRAY_IDLE_CPU_PCT=0%`**, 8-part HTTP 206 download `DOWNLOAD_SHA256_MATCH=True`, updated user's `HKCU\...\Run\IdmCloneRust` to `v1.0.1`, and verified C# `dist/` & `idmclone.db` untouched.

### 2026-12-12 — Rust Idle CPU Optimization (0% CPU Hidden & Visible) & Live Rust vs C# Benchmark
- **Files Touched**:
  - `rust-idm/src/windows_os.rs`, `rust-idm/src/main.rs`, `rust-idm/src/ui/app.rs` — Added `is_window_visible_by_title()`, removed the 200ms background `wake_stop` repaint thread, added an `mgr_event_rx` relay waking hidden windows only for completion power countdowns, guarded `ctx.request_repaint()` behind `is_window_visible_by_title()`, and changed idle visible repaint cadence to `1000ms` (with zero scheduled repaints while hidden).
- **Why / Root Cause**: Live footprint benchmarking against C# v2.0.0 revealed `request_repaint()` on a hidden Win32 window switched `eframe 0.31` into `ControlFlow::Poll` without receiving `WM_PAINT`, burning ~11.4–12.0% CPU while minimized.
- **Verification**:
  - `scripts/build-rust-release.ps1`: `cargo test --release` **7/7** passed (`0 warnings`), produced `IdmClone-Rust-v1.0.0-win-x64-portable.exe` (`9,753,600` B) & `IdmClone-Rust-v1.0.0-win-x64-setup.exe` (`5,246,588` B).
  - Live benchmark (`compare-footprint.ps1`, 8-core Windows host):
    - **Rust v1.0.0 (minimized)**: `ReadyMs=462`, `WorkingSetMB=82.7`, `IdleCpuPct=0%` (vs **C# v2.0.0 (minimized)**: `ReadyMs=1187`, `WorkingSetMB=229.0`, `IdleCpuPct=0.16%`).
    - **Rust v1.0.0 (visible)**: `ReadyMs=526`, `WorkingSetMB=84.7`, `IdleCpuPct=0%` (vs **C# v2.0.0 (visible)**: `ReadyMs=1157`, `WorkingSetMB=254.6`, `IdleCpuPct=0.04%`).
  - Full E2E (`verify-rust-e2e.ps1`): `/health` OK, 8-part HTTP 206 `SHA256_MATCH=True`, visible UI title OK, manifest + 4 browser HKCU keys OK, Native Messaging capture `{"ok":true}` + `NATIVE_CAPTURE_SHA256_MATCH=True`.

### 2026-12-12 — Rust UI Font Weight: Semibold -> Regular
- **Files Touched**:
  - `rust-idm/src/ui/theme.rs` — `load_windows_fonts` now prefers `segoeui.ttf` (Regular), then `arial.ttf`, `tahoma.ttf`, with `seguisb.ttf` only as last fallback. Enlarged text sizes (`Body=15`, `Button=14.5`, `Small=13`) and contrast palette kept.
- **Why / Root Cause**: User reported text was too bold after switching to Segoe UI Semibold.
- **Verification**:
  - `scripts/build-rust-release.ps1`: `cargo test --release` **7/7** passed; rebuilt `IdmClone-Rust-v1.0.0-win-x64-portable.exe` (`9,750,016` B) and `IdmClone-Rust-v1.0.0-win-x64-setup.exe` (`5,246,970` B). (Script exit code 1 was caused by piping cargo stderr through `2>&1 | Select-String` in PowerShell 5.1; build/test/ISCC output all succeeded.)
  - Live E2E (`verify-rust-e2e.ps1`): `/health` OK, 8-part HTTP 206 download `SHA256_MATCH=True`, visible UI title OK, manifest origins = 1, HKCU Google/Microsoft/BraveSoftware/CocCoc = True, Native Messaging capture `{"ok":true}` + `NATIVE_CAPTURE_SHA256_MATCH=True`; C# `dist/` and `idmclone.db` (73,728 B) untouched.

### 2026-12-12 — Rust Browser Registration Fix & Typography/Readability Upgrade
- **Files Touched**:
  - `rust-idm/src/bridge.rs` — Added `normalize_extension_id`, `build_allowed_origins` (deduplicates `allowed_origins` & validates 32-char `a-p` IDs), `clean_exe_path` (strips `\\?\` prefix), `native_host_status()`, multi-browser HKCU registration (Chrome, Edge, Brave, Cốc Cốc, Chromium, Vivaldi), Native Messaging `ensure_bridge_ready()` auto-launch if desktop app is offline, and `include_bytes!` embedded 10 extension files with `locate_or_extract_extension_dir()` into `%LOCALAPPDATA%\IdmClone\extension\`. Added 2 unit tests (`normalize_extension_id_strips_prefix_and_validates`, `build_allowed_origins_deduplicates_default`).
  - `rust-idm/src/ui/{theme,widgets,app}.rs` — Switched default UI font to `C:\Windows\Fonts\seguisb.ttf` (Segoe UI Semibold for crisp `ab_glyph` rasterization) + `consola.ttf` monospace; boosted global typography (`Small=13`, `Body=15`, `Button=14.5`, `Heading=19`), palette contrast, toolbar button sizing (`72x58`), sidebar (`215px`, `28px` rows), table (`30px` header, `28px` rows), Progress viewport (`580x560`/`285`), and redesigned Options -> Browser Integration tab (`660px` wide scrollable layout, live `native_host_status()`, Open Extension Folder button, Copy Token button, Repair Browser Registration, validated Custom Extension ID input + colored feedback).
- **Why / Root Cause**: User reported browser registration errors and small/hard-to-read fonts in Rust edition. Previous `register_native_host` emitted duplicate `allowed_origins`, lacked ID validation, lacked extension folder extraction for Portable mode, did not auto-launch desktop app from Native Messaging stdio, and used cramped `11-12px` regular fonts under `ab_glyph`.
- **Verification**:
  - `cargo test --release`: **7/7** tests passed (`0 warnings, 0 errors`, 0.03s).
  - `scripts/build-rust-release.ps1`: rebuilt `dist-rust/IdmClone-Rust-v1.0.0-win-x64-portable.exe` (`9,750,016` B) & `dist-rust/IdmClone-Rust-v1.0.0-win-x64-setup.exe` (`5,246,921` B).
  - Live E2E: `--dry-run-power --minimized` (`SHA256_MATCH=True` 8-part HTTP 206), visible UI (`MainWindowTitle="IDM Clone (Rust) - Internet Download Manager"`), verified single-entry `allowed_origins` manifest & HKCU keys (`Google`, `Microsoft`, `BraveSoftware`, `CocCoc`), Node Native Messaging stdio forward (`{"ok":true}`, `NATIVE_CAPTURE_SHA256_MATCH=True`), and verified C# `dist/` + `idmclone.db` untouched.

### 2026-12-12 — Rust Edition V1.0.0 (Native Multi-Segment HTTP/HLS Engine + 60 FPS `eframe`/`egui` UI Alongside C# V2.0.0)
- **Files Touched**:
  - `rust-idm/Cargo.toml`, `rust-idm/build.rs`, `rust-idm/src/{main,models,storage,throttler,scheduler,windows_os,bridge,downloader,manager,i18n}.rs` — Built native Rust downloader engine: 16-connection HTTP range downloader + pause/resume + sequential merge, HLS `.m3u8` FFmpeg/TS fallback, atomic token-bucket throttler, multi-queue time Scheduler, Win32 power actions (`--dry-run-power`) & single-instance mutex + `HKCU\...\Run\IdmCloneRust`, `127.0.0.1:19742` HTTP bridge (`/health`, `/capture`) + 4-byte LE Native Messaging host, and isolated atomic `%LOCALAPPDATA%\IdmCloneRust\state.json`.
  - `rust-idm/src/ui/{mod,theme,icons,widgets,app}.rs` — Built 60 FPS `eframe`/`egui` UI with Light/Dark themes (`segoeui.ttf`), VI/EN live toggle, glossy vector toolbar & category icons, Aero green `draw_idm_progress_bar`, signature pink+cobalt `draw_segment_progress_bar`, fixed-size non-taskbar `Download Progress` viewports (`with_resizable(false)`, `with_taskbar(false)`), 30s Completion Countdown viewport, 2-tab Scheduler & Options dialogs, and dynamic `tray-icon` menu with Win32 hidden-window restore handlers (`show_window_by_title`).
  - `installer/IdmCloneRust.iss`, `scripts/build-rust-release.ps1` — Created standalone Rust portable + Inno Setup packager writing strictly to `dist-rust/`, preserving `dist/` and all C# source/DB files untouched.
- **Why / Root Cause**: User requested a native Rust edition for maximum UI/runtime smoothness (`siêu mượt`) without deleting any existing C# files. Live E2E verification (`--dry-run-power --minimized`) revealed `eframe`/`winit` suspends `App::update()` while hidden to tray, so `/capture` auto-start, scheduler ticker, queue pumping, and tray click restore were decoupled from `egui` frame ticks via Tokio/OS relay + `ShowWindow`.
- **Verification**:
  - `cargo test --release`: **5/5** tests passed (`0 warnings, 0 errors`, 0.03s): `shutdown_args_and_dry_run_work`, `one_time_and_periodic_schedules_match_properly`, `stop_schedule_and_dedupe_work`, `native_messaging_4byte_le_framing_roundtrip`, `multi_segment_download_and_pause_resume_match_exact_bytes`.
  - `scripts/build-rust-release.ps1`: built `dist-rust/IdmClone-Rust-v1.0.0-win-x64-portable.exe` (`9,670,656` bytes) and `dist-rust/IdmClone-Rust-v1.0.0-win-x64-setup.exe` (`5,232,800` bytes).
  - Live E2E against `dist-rust/IdmClone-Rust-v1.0.0-win-x64-portable.exe`:
    - `--dry-run-power --minimized`: `GET /health` returned `{"ok":true,"engine":"rust","version":"1.0.0","port":19742}`, `POST /capture` (`autoStart=true`, `maxConnections=8`) downloaded deterministic 4 MiB payload across `HEAD=1` + `PARTIAL_206=8` requests with `SHA256_MATCH=True` (`5383D4FB62F5B9ECBE4EE160841A7935642D2CC3DA435EB39A5F1CC06DA69904`).
    - Visible UI launch (`--dry-run-power`): stayed alive with `MainWindowTitle = "IDM Clone (Rust) - Internet Download Manager"`.
    - Confirmed `dist/` (`IdmClone-v2.0.0-win-x64-portable.exe` 72,842,490 B, `setup.exe` 51,941,646 B) and `%LOCALAPPDATA%\IdmClone\idmclone.db` (`73,728` B) remained untouched.
- **Files Touched**:
  - `src/IdmClone.Core/Models/DownloadQueue.cs`, `Manager/QueueScheduleEvaluator.cs`, `Persistence/SqliteDownloadRepository.cs`, `Manager/DownloadManager.cs`, `tests/IdmClone.Core.Tests/QueueSchedulerTests.cs` — Implemented persistent multi-queue storage (`LoadQueues`/`SaveQueues`), `DownloadManager` 5-second background schedule evaluator (`EvaluateSchedules` with minute-level deduplication for `StartAt`/`StopAt`, one-time date, and weekday recurrence), queue CRUD, ordered `OrderedItemIds` movement (`MoveUp`/`MoveDown`), per-queue concurrency slots, and `QueueCompletedWithAction` firing power actions when all files in a queue finish.
  - `src/IdmClone.App/Views/SchedulerWindow.xaml(.cs)`, `BatchDownloadWindow.xaml(.cs)`, `Localization/Strings.en.xaml`, `Strings.vi.xaml`, `Themes/ControlStyles.xaml` — Created 2-tab Win32 IDM Scheduler dialog (`Schedule` + `Files in the queue`) with custom queue create/delete/start/stop, batch URL list importer (paste URLs or import `.txt`), and theme-aware `ListBox`/`RadioButton` styles.
  - `src/IdmClone.App/MainWindow.xaml(.cs)`, `Views/DownloadInfoWindow.xaml(.cs)`, `Models/DownloadRowViewModel.cs`, `App.xaml.cs`, `Helpers/WindowSnapshotHelper.cs` — Added glossy 3D `Scheduler` clock button on toolbar, `Tasks -> Add Batch Download`, `Downloads -> Scheduler...`, dynamic `Queues` tree children + active-queue start/stop, `Move to Queue` grid context submenu, minitray `Scheduler...`, queue picker in `DownloadInfoWindow`, and bumped version to `2.0.0` across all 6 version files.
- **Verification**:
  - `dotnet test`: **34/34** Release & Debug tests passed (`0 warnings, 0 errors`), including `QueueSchedulerTests` covering one-time/periodic/stop schedule evaluation, SQLite queue persistence, list reordering, and end-to-end timed queue triggering over HTTP.
  - Visual QA: `SchedulerWindow` Light/Dark screenshots (`sched_light`, `sched_dark`) and updated toolbar (`light/snap_005_main.png`) passed subagent visual audit; `visual_self_check.mjs` passed both Light & Dark animation + countdown + `NoResize`/`ShowInTaskbar=false` checks.
  - `scripts/build-release.ps1`: generated strictly 2 latest-only `v2.0.0` deliverables in `dist/` (`IdmClone-v2.0.0-win-x64-portable.exe` 69.47 MB, `IdmClone-v2.0.0-win-x64-setup.exe` 49.54 MB).
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `IdmClone-v2.0.0-win-x64-portable.exe` launched with `HasExited=False`, `/health` returned `{"ok":true,"version":"2.0.0","port":19742}`, and `%LOCALAPPDATA%\IdmClone\idmclone.db` verified clean (`TEST_ROWS: []`, `TOTAL_ROWS: 2`, `QUEUES: ['Main Download Queue']`).

### 2026-12-12 — V1.9.0 Completion Power Actions (Shutdown / Sleep / Hibernate / Restart / Lock / Exit) & 30s Safety Countdown
- **Files Touched**:
  - `src/IdmClone.Core/Models/CompletionPowerAction.cs`, `DownloadItem.cs`, `CaptureRequest.cs`, `Manager/DownloadManager.cs`, `Bridge/PowerActionRunner.cs`, `tests/IdmClone.Core.Tests/PowerActionRunnerTests.cs` — Added `CompletionPowerAction` enum (`None`, `ExitApp`, `Sleep`, `Hibernate`, `Shutdown`, `Restart`, `Lock`), runtime completion flags on `DownloadItem`/`CaptureRequest`, OS power executor (`shutdown.exe` for Shutdown/Restart with optional `/f`, P/Invoke `powrprof.dll!SetSuspendState` for Sleep/Hibernate, `user32.dll!LockWorkStation` for Lock, plus `--dry-run-power` safe test mode), and unit tests.
  - `src/IdmClone.App/Views/PowerActionCountdownWindow.xaml(.cs)` — Added topmost 30-second countdown dialog (`IdmProgressBar`, `Execute Now`, default `Cancel`) giving users a safe abort window before any power action runs.
  - `src/IdmClone.App/Views/DownloadProgressWindow.xaml(.cs)`, `Localization/Strings.en.xaml`, `Strings.vi.xaml` — Upgraded `"Options on completion"` tab with `Exit IDM Clone when done`, `Turn off / power action when done` dropdown, `Wait until all active downloads finish`, and `Force processes to terminate`.
  - `src/IdmClone.App/MainWindow.xaml(.cs)`, `App.xaml.cs`, `Helpers/WindowSnapshotHelper.cs` — Added `Downloads -> When Done` menu & dynamic minitray submenu, `StatusBar` armed indicator (`When done: <Action>`), multi-download wait orchestration in `OnManagerDownloadCompleted`, and bumped version to `1.9.0` across all 6 version files.
- **Verification**:
  - `visual_self_check.mjs` (`--dry-run-power` + `onCompleteAction: "Sleep"` in both `--theme Light` & `--theme Dark`): SHA-256 matched; pixel-diff confirmed animations; `progress_meta.json` verified `NoResize`, `ShowInTaskbar=false`, tray `When Done` submenu; `snap_011..016_countdown.png` captured cleanly; subagent visual QA confirmed **PASS** on Light & Dark countdown dialogs.
  - `scripts/build-release.ps1`: **30/30** Release tests passed (`0 warnings, 0 errors`), generated strictly 2 latest-only deliverables in `dist/` (`IdmClone-v1.9.0-win-x64-portable.exe` 69.45 MB, `IdmClone-v1.9.0-win-x64-setup.exe` 49.53 MB).
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `IdmClone-v1.9.0-win-x64-portable.exe` launched with `HasExited=False`, `/health` returned `{"ok":true,"version":"1.9.0","port":19742}`, and `%LOCALAPPDATA%\IdmClone\idmclone.db` verified clean (`TEST_ROWS: []`, `TOTAL_ROWS: 2`).

### 2026-12-12 — V1.8.0 Fixed-Size Non-Taskbar Progress Window & Minitray Active Download Access
- **Files Touched**:
  - `src/IdmClone.App/Views/DownloadProgressWindow.xaml(.cs)` — Set `ResizeMode="NoResize"` and `ShowInTaskbar="False"`, and removed per-dialog `TaskbarItemInfo` so active downloads add zero extra Taskbar buttons and cannot be manually resized (`<< Hide details` / `Show details >>` collapse/expand still works).
  - `src/IdmClone.App/MainWindow.xaml.cs`, `Localization/Strings.en.xaml`, `Strings.vi.xaml` — Upgraded minitray `ContextMenuStrip` to populate live active downloads (`% — FileName (Speed)`) and `Show All Active Progress (N)` on `Opening` (plus localized `"No active downloads"` / `"Không có lượt tải đang chạy"`), and updated `ShowProgressWindow` so tray clicks open/focus progress windows even when `MainWindow` is hidden in tray.
  - `src/IdmClone.App/Helpers/WindowSnapshotHelper.cs` — Wrote `progress_meta.json` during `--snapshot-dir` visual tests (recording `resizeMode`, `showInTaskbar`, dimensions, and `trayItems`).
  - Bumped version to `1.8.0` across `IdmClone.App.csproj`, `Strings.vi/en.xaml`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs`, and `extension/manifest.json`.
- **Verification**:
  - `visual_self_check.mjs` (both `--theme Light` and `--theme Dark`): SHA-256 matched; pixel-diff confirmed live animation in Light (`total=6134, overallBar=2457, segmentBar=2020`) and Dark (`total=5956, overallBar=2264, segmentBar=2059`); `progress_meta.json` asserted `resizeMode="NoResize"`, `showInTaskbar=false`, `width=530`, `height=558`, and active download entry in `trayItems`; subagent visual QA confirmed **PASS** on `NoResize` 8-row layout with zero clipping.
  - `scripts/build-release.ps1`: **10/10** Release tests passed (`0 warnings, 0 errors`), generated strictly 2 latest-only deliverables in `dist/` (`IdmClone-v1.8.0-win-x64-portable.exe` 69.44 MB, `IdmClone-v1.8.0-win-x64-setup.exe` 49.51 MB).
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `IdmClone-v1.8.0-win-x64-portable.exe` launched cleanly (`HasExited=False`), `/health` returned `{"ok":true,"version":"1.8.0","port":19742}`, and `%LOCALAPPDATA%\IdmClone\idmclone.db` verified clean (`TEST_ROWS: []`, `TOTAL_ROWS: 2`).

### 2026-12-12 — V1.7.0 Authentic Original IDM 6.4x UI Overhaul & Light/Dark Visual Verification
- **Files Touched**:
  - `src/IdmClone.App/Themes/LightTheme.xaml`, `DarkTheme.xaml`, `ControlStyles.xaml` — Switched to authentic Win32 / IDM Light (`#F0F0F0` chrome, `#FFFFFF` uniform rows, glossy silver-blue 4-stop `ToolbarGradientBrush`, `#CCE8FF` selection) and IDM 6.42 Charcoal Dark (`#202020`/`#191919`, `#264F78` selection); fixed `TabItem` `IsSelected` Foreground/FontWeight inheritance bug that leaked blue bold text into children; added native Win32 flat dialog `Button`/`PrimaryButtonStyle` and theme-aware slim `ScrollBar` styling.
  - `src/IdmClone.App/Helpers/CategoryIconHelper.cs`, `FormatHelper.cs` — Added multi-color frozen `DrawingImage` category icons (WinRAR stacked books, folded doc, green music note, blue-titlebar app window, filmstrip) and classic IDM speed/ETA formatting (`MB/sec`, `KB/sec`, `2 sec`).
  - `src/IdmClone.App/Controls/IdmProgressBar.cs`, `SegmentProgressBar.cs` — Updated `IdmProgressBar` to square classic Windows 2-band Aero green gloss with black-on-fill text contrast and softened 115-alpha sheen; rebuilt `SegmentProgressBar` with IDM's signature `#FFFFFF` track, crisp 1.5px `#F52498` pink vertical start-position lines, cobalt-blue fills, active cyan-white tips, and merging wave.
  - `src/IdmClone.App/MainWindow.xaml(.cs)`, `Views/DownloadProgressWindow.xaml(.cs)`, `DownloadInfoWindow.xaml(.cs)`, `DownloadCompleteWindow.xaml(.cs)` — Upgraded toolbar to 32x32 multi-layer glossy 3D vector icons, stripped `(0)` count clutter from the category tree, synced `DataGrid` column widths (zero horizontal scrollbar), sized `DownloadProgressWindow` to `530x558` showing all 8 connection rows cleanly without a scrollbar, removed overlay text from overall progress bar, and fixed unboxed `DownloadInfoWindow` preview icons.
  - `src/IdmClone.App/App.xaml.cs`, `Helpers/WindowSnapshotHelper.cs` — Added non-persistent `--theme Light/Dark` CLI flag and fixed `WindowSnapshotHelper` `VisualOffset` rendering via `VisualBrush` for symmetric 4-sided window captures.
  - Bumped version to `1.7.0` across `IdmClone.App.csproj`, `Strings.vi/en.xaml`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs`, and `extension/manifest.json`.
- **Verification**:
  - `visual_self_check.mjs` (both `--theme Light` and `--theme Dark`): SHA-256 matched; pixel-diff confirmed live animation in Light (`total=5108, overallBar=1437, segmentBar=2024`) and Dark (`total=4940, overallBar=1382, segmentBar=1650`) across `514x519` symmetric progress captures; read-only subagent visual audit confirmed **PASS** on all 4 Light/Dark PNGs (8 rows unclipped, no white Dark-Mode scrollbar, crisp inline percentage text, zero remaining defects).
  - `scripts/build-release.ps1`: **10/10** Release tests passed (`0 warnings, 0 errors`), generated strictly 2 latest-only deliverables in `dist/` (`IdmClone-v1.7.0-win-x64-portable.exe` 69.44 MB, `IdmClone-v1.7.0-win-x64-setup.exe` 49.52 MB).
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `IdmClone-v1.7.0-win-x64-portable.exe` launched with `HasExited=False`, `MainWindowTitle=IDM Clone - Internet Download Manager`, `/health` returned `{"ok":true,"version":"1.7.0","port":19742}`, and `%LOCALAPPDATA%\IdmClone\idmclone.db` verified clean (`TEST_ROWS: []`, `TOTAL_ROWS: 2`).

### 2026-12-12 — V1.6.0 Live Progress Animations, Taskbar Progress & Visual Self-Check
- **Files Touched**:
  - `src/IdmClone.App/Controls/IdmProgressBar.cs`, `SegmentProgressBar.cs` — Created 30 FPS animated emerald-green `IdmProgressBar` (sweeping sheen, indeterminate Aero pulse, dual-pass white/dark centered label, paused/error states) and upgraded `SegmentProgressBar` with 30 FPS active-tip glow, sweeping sheen, slot divider ticks, and emerald merging wave.
  - `src/IdmClone.App/Views/DownloadProgressWindow.xaml(.cs)`, `MainWindow.xaml(.cs)`, `Models/DownloadRowViewModel.cs` — Wired `IdmProgressBar`, animated header arrow, native Windows `TaskbarItemInfo` progress, in-place `ObservableCollection<SegmentRow>` updates, `"Receiving data..."` status text, and `ShowProgressWindow` on `AutoStart`.
  - `src/IdmClone.App/App.xaml.cs`, `Helpers/WindowSnapshotHelper.cs`, `Themes/ControlStyles.xaml` — Fixed `_bridgeServer.Start()` startup race before `MainWindow` subscription, fixed `PrimaryButtonStyle` white text contrast, fixed `File Name` ellipsis (`Grid` cell layout) and `SegmentsGrid` padding/rows, and added `--snapshot-dir` for headless-safe `RenderTargetBitmap` self-verification.
  - Bumped version to `1.6.0` across `IdmClone.App.csproj`, `Strings.vi/en.xaml`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs`, and `extension/manifest.json`.
- **Verification**:
  - `scripts/build-release.ps1`: 10/10 Release tests passed (`0 warnings, 0 errors`), generated latest-only `dist/IdmClone-v1.6.0-win-x64-portable.exe` and `dist/IdmClone-v1.6.0-win-x64-setup.exe`.
  - Live visual & animation self-check (`visual_self_check.mjs`): verified 8 MB throttled multi-segment download SHA-256 match, non-zero 250ms frame pixel diffs (`overallBar=2350`, `segmentBar=2890`), and visual audit of rendered screenshots.

### 2026-12-12 — V1.5.0 100% Original IDM Visual Layout & Dialog Redesign
- **Files Touched**:
  - `src/IdmClone.App/Themes/LightTheme.xaml`, `DarkTheme.xaml`, `ControlStyles.xaml` — Added classic IDM toolbar/header gradients (`ToolbarGradientBrush`, `GridHeaderGradientBrush`), sky-blue toolbar hover states, dense 25px `DataGridRow` height, and full subtle `All` gridlines.
  - `src/IdmClone.App/Helpers/CategoryIconHelper.cs`, `Models/DownloadRowViewModel.cs` — Added `CategoryToGeometryConverter` & `CategoryToBrushConverter` for colorful per-file-type icons in the table and dialogs, plus compact `Q` column and active-only DataGrid progress bars.
  - `src/IdmClone.App/Controls/SegmentProgressBar.cs` — Upgraded to IDM's glossy vertical gradient chunk bar with top highlight and dark segment tick lines.
  - `src/IdmClone.App/MainWindow.xaml`, `Views/DownloadInfoWindow.xaml(.cs)`, `DownloadProgressWindow.xaml(.cs)`, `DownloadCompleteWindow.xaml(.cs)`, `AddUrlWindow.xaml` — Redesigned toolbar (colorful 28x28 icons), golden-folder category tree, dense file-icon grid, asymmetric Download File Info with 46x46 file preview, and IDM Progress Dialog with overall bar + action buttons right underneath + collapsible chunk details.
  - Bumped version to `1.5.0` across `IdmClone.App.csproj`, `Strings.vi/en.xaml`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs`, and `extension/manifest.json`.
- **Verification**:
  - `scripts/build-release.ps1`: 10/10 Release tests passed (`0 warnings, 0 errors`), generated latest-only `dist/IdmClone-v1.5.0-win-x64-portable.exe` and `dist/IdmClone-v1.5.0-win-x64-setup.exe`.
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `IdmClone-v1.5.0-win-x64-portable.exe` launched visibly with zero XAML errors and `/health` returned `version: "1.5.0"`.

### 2026-12-12 — V1.4.0 Single-File Portable EXE & Latest-Only Release Output
- **Files Touched**:
  - `src/IdmClone.Core/Bridge/NativeMessagingBridge.cs`, `NativeHostInstaller.cs`, `src/IdmClone.NativeHost/Program.cs`, `src/IdmClone.App/App.xaml.cs` — Shared stdio Native Messaging bridge so the single-file portable `.exe` handles Chrome/Edge `chrome-extension://` invocations directly and stores `com.idmclone.host.json` in `%LOCALAPPDATA%\IdmClone\` (leaving zero clutter next to the portable `.exe`).
  - `src/IdmClone.App/IdmClone.App.csproj`, `Views/OptionsWindow.xaml.cs`, `.gitignore` — Embedded `Assets\extension.zip` for single-file extraction to `%LOCALAPPDATA%\IdmClone\extension\`.
  - `scripts/build-release.ps1`, `README.md` — Cleans `dist/` on every run to keep only the latest version (`IdmClone-v<ver>-win-x64-portable.exe` + `IdmClone-v<ver>-win-x64-setup.exe`).
- **Verification**:
  - `scripts/build-release.ps1`: 10/10 Release tests passed (`0 warnings, 0 errors`).
  - Standalone live test (`$env:DOTNET_ROOT = ""`) on `dist/IdmClone-v1.4.0-win-x64-portable.exe`: `/health` returned `1.4.0`, built-in `chrome-extension://` stdio framing returned valid JSON response, and `dist/` contains strictly the 2 latest `.exe` files.

### 2026-12-12 — V1.4.0 Zero-Config Browser Auto-Registration & 1-Click FFmpeg Installer
- **Files Touched**:
  - `extension/manifest.json`, `src/IdmClone.Core/Bridge/NativeHostInstaller.cs`, `src/IdmClone.App/App.xaml.cs`, `installer/IdmClone.iss` — Pinned deterministic RSA `"key"` (`DefaultExtensionId = kgakekdkkigdnfpdmdpmiieocibgpocn`), auto-registered Chrome/Edge Native Messaging Host on app startup and during Setup installation.
  - `src/IdmClone.Core/Engine/FfmpegManager.cs`, `src/IdmClone.Core/Engine/HlsDownloader.cs` — Added automatic FFmpeg path discovery (app dir, `tools\`, `%LOCALAPPDATA%\IdmClone\tools\`, `PATH`) and 1-click official essentials zip downloader.
  - `src/IdmClone.App/Views/OptionsWindow.xaml(.cs)`, `Localization/Strings.vi/en.xaml`, `IdmClone.App.csproj`, `MainWindow.xaml.cs`, `LocalBridgeServer.cs` — Simplified Browser tab (`Open Extension Folder`), added FFmpeg status + 1-click download button, bumped version to `1.4.0`.
  - `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs`, `README.md` — Added `DefaultExtensionId_MatchesManifestPublicKey` and `FfmpegManager_ResolveFfmpegPath_FindsLocalTool`, updated docs.
- **Verification**:
  - `scripts/build-release.ps1`: 10/10 Release tests passed; generated `dist/IdmClone-v1.4.0-win-x64-portable.zip` and `dist/IdmClone-v1.4.0-win-x64-setup.exe`.

### 2026-12-12 — V1.3.0 Release Packaging Pipeline (Portable ZIP + Setup EXE)
- **Files Touched**:
  - `installer/IdmClone.iss` — Created Inno Setup 6 installer script (per-user `PrivilegesRequired=lowest`, LZMA2/max compression, Desktop shortcut & optional Windows Startup tasks, app icon).
  - `scripts/build-release.ps1` — Created automated release script: runs tests, publishes self-contained `win-x64` (`IdmClone.NativeHost` + `IdmClone.App`), bundles `extension/` + `README.md`, strips `.pdb`, builds `dist/IdmClone-v<ver>-win-x64-portable.zip` and `dist/IdmClone-v<ver>-win-x64-setup.exe`.
  - `.gitignore`, `README.md` — Excluded `dist/` and documented release packaging command.
- **Verification**:
  - `powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1`: 8/8 Release tests passed; generated `dist/IdmClone-v1.3.0-win-x64-portable.zip` (67.89 MB) and `dist/IdmClone-v1.3.0-win-x64-setup.exe` (49.49 MB).
  - Standalone live test (`$env:DOTNET_ROOT = ""`): `dist/portable/IdmClone.App.exe` launched cleanly (`MainWindowTitle=IDM Clone - Trình Quản Lý Tải Xuống`) and `/health` returned `{"ok":true,"version":"1.3.0","port":19742}`.

### 2026-12-12 — V1.3.0 Version Consistency Across About, Assembly, Bridge & Extension
- **Files Touched**:
  - `src/IdmClone.App/Localization/Strings.vi.xaml`, `Strings.en.xaml`, `MainWindow.xaml.cs`, `IdmClone.App.csproj` — Updated `Loc_Msg_About`, fallback text, and `<Version>1.3.0</Version>`.
  - `src/IdmClone.Core/Bridge/LocalBridgeServer.cs`, `extension/manifest.json` — Updated `/health` version and MV3 extension manifest version to `1.3.0`.
- **Verification**:
  - `dotnet build IdmClone.sln`: 0 warnings, 0 errors; `dotnet test`: 8/8 passed; live `IdmClone.App.exe` `/health` returned `"version":"1.3.0"`.

### 2026-12-12 — V1.3 Fix Light Mode TreeViewItem Selection Highlight
- **Files Touched**:
  - `src/IdmClone.App/Themes/LightTheme.xaml`, `DarkTheme.xaml`, `ControlStyles.xaml` — Moved `SystemColors.Highlight*` and `InactiveSelectionHighlight*` brushes into theme dictionaries (`#D6E8FF`/`#0F172A` for Light, `#284B7A`/`#F1F5FA` for Dark) and removed hardcoded dark `#284B7A` from `TreeViewItem`.
- **Why / Root Cause**:
  - Hardcoded `#284B7A` in `ControlStyles.xaml` made selected `TreeViewItem` rows overly dark in Light Mode.
- **Verification**:
  - `dotnet build IdmClone.sln`: 0 warnings, 0 errors; `dotnet test`: 8/8 passed; live `IdmClone.App.exe` startup + `/health` verified.

### 2026-12-12 — V1.2 Fix Dark Mode Dropdown Menu & ContextMenu Popup Templates
- **Files Touched**:
  - `src/IdmClone.App/Themes/ControlStyles.xaml` — Added full `ControlTemplate` overrides for `ContextMenu`, `MenuItem.SeparatorStyleKey`, and all 4 `MenuItem` roles (`TopLevelHeader`, `TopLevelItem`, `SubmenuHeader`, `SubmenuItem`) using `PopupBgBrush`, `BorderBrushMain`, `RowHoverBrush`, and `TextPrimaryBrush`/`TextMutedBrush`.
- **Why / Root Cause**:
  - Default WPF Aero `MenuItem` templates hardcode a white submenu `Popup` background, causing white-on-white unreadable dropdown menus in Dark Mode.
- **Verification**:
  - `dotnet build IdmClone.sln`: 0 warnings, 0 errors; `dotnet test`: 8/8 passed; live `IdmClone.App.exe` startup + `/health` verified.

### 2026-12-12 — V1.1 Dark Mode Contrast, App Icon, Start with Windows, VI/EN Localization & IDM Auto-Scaling
- **Files Touched**:
  - `src/IdmClone.Core/Models/AppSettings.cs`, `src/IdmClone.Core/Bridge/StartupManager.cs` — Added `Language` (`vi`/`en`), `StartWithWindows`, window geometry (`MainWindowWidth/Height/Left/Top/Maximized`, `SidebarWidth`), and `HKCU\...\Run` startup helper with `DOTNET_ROOT` safeguard.
  - `src/IdmClone.App/Assets/idmclone.ico`, `IdmClone.App.csproj`, `Helpers/WindowAppearanceHelper.cs` — Generated 16/32/48/256 multi-size `.ico`, enabled `PerMonitorV2` DPI, DWM dark/light title bars, and tray icon loading.
  - `src/IdmClone.App/Themes/DarkTheme.xaml`, `LightTheme.xaml`, `ControlStyles.xaml`, `ThemeManager.cs` — Built high-contrast Dark palette and full implicit WPF templates (`Menu`, `MenuItem`, `TabItem`, `ComboBox`, `TextBox`, `CheckBox`, `Button`, `DataGrid`, `TreeView`).
  - `src/IdmClone.App/Localization/Strings.vi.xaml`, `Strings.en.xaml`, `LocalizationManager.cs`, `Helpers/FormatHelper.cs` — Added full Vietnamese/English live localization across all UI controls, dialogs, tray menu, and download statuses.
  - `src/IdmClone.App/App.xaml(.cs)`, `MainWindow.xaml(.cs)`, `Views/*.xaml(.cs)` — Added category tree icons, persisted window placement, proportional DataGrid columns, `SizeToContent="Height"` dialogs, IDM-style `Hide/Show details` toggle in `DownloadProgressWindow`, and Language + Start with Windows in `OptionsWindow`.
  - `tests/IdmClone.Core.Tests/CoreIntegrationTests.cs` — Added settings persistence coverage for new fields and `StartupManager_EnableCheckDisable_RoundTripsCleanly`.
- **Verification**:
  - `dotnet build IdmClone.sln`: 0 warnings, 0 errors.
  - `dotnet test IdmClone.sln --no-build --verbosity normal`: 8/8 passed.
  - Live UI startup (`IdmClone.App.exe`) verified visible `MainWindowTitle = "IDM Clone - Trình Quản Lý Tải Xuống"` and `GET /health` -> `ok: true`; `e2e_live.mjs` passed SHA-256 & SQLite verification.

### 2026-12-12 — V1 Initial Implementation & Live Verification
- **Files Touched**:
  - `IdmClone.sln`, `.gitignore`, `run-idm-clone.cmd`, `README.md` — Solution setup, launcher with `DOTNET_ROOT`, and user documentation.
  - `src/IdmClone.Core/**` — Created domain models (`DownloadItem`, `DownloadSegment`, `AppSettings`, `CaptureRequest`, `DownloadCategory`), `HttpMetadataProber`, `SpeedThrottler`, `MultiSegmentDownloader`, `HlsDownloader`, `SqliteDownloadRepository`, `DownloadManager`, `LocalBridgeServer`, `NativeHostInstaller`.
  - `src/IdmClone.NativeHost/Program.cs` — Created Chrome/Edge stdio Native Messaging bridge with auto-launch and `--register`.
  - `src/IdmClone.App/**` — Created WPF desktop UI (`App`, `MainWindow`, `SegmentProgressBar`, `ThemeManager`, Light/Dark themes, `AddUrlWindow`, `DownloadInfoWindow`, `DownloadProgressWindow`, `DownloadCompleteWindow`, `OptionsWindow`).
  - `extension/**` — Created MV3 extension (`manifest.json`, `background.js`, `content.js`, `content.css`, `popup.html`, `popup.js`, `popup.css`, generated PNG icons).
  - `tests/IdmClone.Core.Tests/**` — Created `TestHttpServer` and 7 real integration tests (`CoreIntegrationTests`).
- **Why / Root Cause Fixes During Implementation**:
  - Fixed `MultiSegmentDownloader` pause handling where re-throwing `OperationCanceledException` prevented clean transition to `DownloadStatus.Paused`.
  - Fixed `LocalBridgeServer` and `NativeHostInstaller` to write BOM-less UTF-8 (`new UTF8Encoding(false)`) after live E2E verification caught UTF-8 BOM breaking strict `JSON.parse()` in Node/Native clients.
  - Added `DOTNET_ROOT` fallback propagation in `IdmClone.NativeHost` when auto-launching `IdmClone.App.exe`.
- **Verification**:
  - `dotnet build IdmClone.sln`: 0 warnings, 0 errors.
  - `dotnet test IdmClone.sln --no-build --verbosity normal`: 7/7 passed (multi-segment 8-conn 4MB SHA-256, dynamic splitting >4 segments, pause/resume, non-range fallback, 200 KB/s speed limiter, SQLite persistence, LocalBridgeServer auth & capture).
  - `node --check` on `extension/background.js`, `content.js`, `popup.js` + `manifest.json` parse: passed.
  - Live E2E (`e2e_live.mjs`): launched `IdmClone.App.exe --minimized`, verified `/health`, sent 4-byte LE framed capture via `IdmClone.NativeHost.exe`, downloaded 2 MB payload, verified SHA-256 match and SQLite `Status = 5` record.
