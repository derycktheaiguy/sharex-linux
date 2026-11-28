# Reverse-engineering report — ShareX 22.5.0 → ShareX Linux

## Target identity (verified)

| Property | Value |
|---|---|
| File | `ShareX-22.5.0-setup-x64.exe` |
| Size | 168,213,936 bytes |
| MD5 | `c2d286d8a9711485172b812255eab3ee` |
| SHA-256 | `0ac699fde6d29c53ec135864509a7b802fa2e9004484f34165095e5a744d4c0f` |
| Format | PE32+ GUI installer, Inno Setup 6.7.0 (`Inno Setup Setup Data (6.7.0)`) |
| Upstream | ShareX v22.5.0, published 2026-11-26 (GitHub Releases API) |
| Authenticode | Signing metadata present (Microsoft ID Verified Code Signing certificate chain references); signature was **not** independently verified in this workspace |

The version is genuine: the GitHub Releases API lists `v22.5.0` with this exact asset and byte size.

## Extraction and payload inventory

`innoextract 1.9` (Ubuntu package, built for Inno Setup ≤ 6.0.5) refuses this 6.7.0 installer
(`Could not determine setup data version`). Rather than build a newer extractor, the **official
portable ZIP** published with the same release was used as the equivalent payload:

- `ShareX-22.5.0-portable-x64.zip`, 232,582,994 bytes
- 852 files, 541,772,399 bytes uncompressed
- `ShareX.exe` (131,840 B, PE32+), `ShareX.dll` (5,217,536 B), `ShareX.ImageEditor.dll`,
  `ShareX.Avalonia.dll`, `ShareX.ScreenCaptureLib.dll`, `ShareX.ScreenRecordingLib.dll`,
  `ShareX.UploadersLib.dll`, `ShareX.OCR.dll`
- Bundled `ffmpeg.exe` — 168,341,248 bytes (explains most of the installer size)
- PaddleOCR models under `Models/PP-OCRv6_*` (9.9 MB detection + 21.2 MB recognition), reused by the Linux build
- .NET runtime and DirectML/Direct2D native libraries
- 5 icon sizes extracted from `ShareX_File_Icon.ico` (16/32/48/256)

## Managed-code reconnaissance

`ilspycmd 11.2` enumerated **628 types** in `ShareX.dll`, including:

- `ShareX.ApplicationConfig`, `TaskSettings`, `HotkeyType`, `HotkeysConfig`
- `CaptureFullscreen`, `CaptureMonitor`, `CaptureRegion`, `CaptureWindow`, `CaptureLastRegion`
- `HotkeyManager`, `HotkeySettingsAvaloniaService`
- `AfterCaptureTasks` and `AfterUploadTasks` flags (copy, save, edit, pin, OCR, upload, …)

## The decisive finding

The installer is a Windows WinForms application, but the 22.5.0 tree also contains
**cross-platform Avalonia projects**:

- `ShareX.Avalonia` — theming, services, controls
- `ShareX.ImageEditor` — the complete annotation editor
- `ShareX.Icons` — vector icons

Built on Linux with the .NET 11 SDK:

```
dotnet build ShareX.ImageEditor.App/ShareX.ImageEditor.App.csproj \
  -c Release -p:RuntimeIdentifier=linux-x64 -p:Platform=x64
Build succeeded. 0 Warning(s), 0 Error(s)
```

The editor launched under Xvfb and exposed a real window:
`ShareX - Image Editor` (1280×720). Its integration API provides exactly the host hooks this port
needs: `CopyImageRequested`, `SaveImageRequested`, `SaveImageAsRequested`, `UploadImageRequested`,
`PinImageRequested`, `CaptureRegionRequested`, `CaptureFullscreenRequested`.

## Port strategy

1. Vendor the three GPL-3.0 Avalonia projects unchanged (`vendor/`).
2. Build a Linux shell (`src/ShareX.Linux`) that owns capture, history, uploads, settings and hotkeys.
3. Host the official `EditorWindow` and wire its callbacks to the shell.
4. Package a self-contained .NET 11 binary as an AppImage.

This preserves the real ShareX editing experience instead of reimplementing annotations, while
replacing Windows-only capture/upload integration with native Linux equivalents.

## Feature mapping

| Windows ShareX concept | Linux implementation |
|---|---|
| `CaptureFullscreen` | Portal screenshot; direct X11 `XGetImage` fallback |
| `CaptureRegion` / `CaptureWindow` | Portal interactive overlay |
| `AfterCaptureTasks` (edit/copy/save/pin/upload) | Configurable after-capture action |
| `AfterUploadTasks` (copy URL) | URL copied to clipboard after upload |
| `HotkeyType` registry | GNOME custom shortcuts + single-instance CLI |
| `TaskSettings` filename pattern | `%y %mo %d %h %mi %s %ms %rand %width %height` |
| Uploaders | Catbox, 0x0.st, Imgur, custom multipart |
| `ShareX.OCR` | Official PP-OCRv6 ONNX engine, CPU runtime on Linux, models from the payload |
| History | Atomic JSON history + thumbnails |

## Not carried over

Screen recording, GIF, scrolling capture, QR, photo/pixel editors and the video tool suite.
The bundled `ffmpeg.exe` and DirectML provider are Windows-only and are not included; the
PaddleOCR models **are** included and run through the cross-platform CPU ONNX runtime.

## Evidence artifacts

- `docs/screenshots/` — shell, settings, history, editor (Xvfb)
- `build/security/` — Trivy and dependency-audit reports
- `docs/VERIFICATION.md` — commands and results
