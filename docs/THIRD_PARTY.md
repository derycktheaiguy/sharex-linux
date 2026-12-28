# Third-party components

ShareX Linux is GPL-3.0-or-later. The AppImage bundles the following components:

| Component | Version | License | Use |
|---|---|---|---|
| ShareX and its libraries (`vendor/ShareX*`) | 22.5.0 (vendored source, modified for Linux) | GPL-3.0 | The application |
| PP-OCRv6 models | 22.5.0 payload | Apache-2.0 | OCR detection/recognition |
| Microsoft.ML.OnnxRuntime | 1.24.4 | MIT | CPU ONNX inference |
| Avalonia UI | 12.2.0 | MIT | Cross-platform UI |
| SkiaSharp / Skia | 3.119.4 | BSD-3-Clause | Raster imaging |
| HarfBuzzSharp | (Avalonia dependency) | MIT | Text shaping |
| Tmds.DBus | 0.95.2 | MIT | D-Bus portal/IPC client |
| .NET runtime | 11.0 | MIT | Self-contained runtime |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | Editor MVVM |
| Newtonsoft.Json | 13.0.4 | MIT | Settings and uploader serialization |
| FluentFTP | 55.1.0 | MIT | FTP uploads |
| SSH.NET | 2026.0.1 | MIT | SFTP uploads |
| Microsoft.Data.Sqlite | 11.0.0 | MIT | History database |
| ZXing.Net | 0.16.11 | Apache-2.0 | QR codes |
| System.Drawing.Common, System.Windows.Extensions, Microsoft.Win32.SystemEvents, ProtectedData | 11.0.0 | MIT | Shared types used by the ShareX source |
| Vortice.Direct2D1/Direct3D11/MediaFoundation | 3.8.3 | MIT | Editor Windows rendering paths (compiled only) |

Upstream ShareX: <https://github.com/ShareX/ShareX>, GPL-3.0.

`ffmpeg` and GStreamer are not bundled. Recording and video tools use the versions installed on the system.

PaddleOCR and ONNX Runtime license texts are included in the AppImage at
`/usr/share/doc/sharex-linux/`. The full GPL-3.0 text is in `COPYING`. The ShareX source used here is also present under
`vendor/`. ShareX Linux is not affiliated with or endorsed by the ShareX Team.
