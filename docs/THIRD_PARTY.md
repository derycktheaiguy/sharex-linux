# Third-party components

ShareX Linux is GPL-3.0-or-later. The AppImage bundles the following components:

| Component | Version | License | Use |
|---|---|---|---|
| ShareX.Avalonia | 22.5.0 (vendored source) | GPL-3.0 | Theming, services, controls |
| ShareX.ImageEditor | 22.5.0 (vendored source) | GPL-3.0 | Official annotation editor |
| ShareX.Icons | 22.5.0 (vendored source) | GPL-3.0 | Icon resources |
| ShareX.OCR | 22.5.0 (vendored source) | GPL-3.0 | PaddleOCR inference pipeline |
| PP-OCRv6 models | 22.5.0 payload | Apache-2.0 | OCR detection/recognition |
| Microsoft.ML.OnnxRuntime | 1.24.4 | MIT | CPU ONNX inference |
| Avalonia UI | 12.2.0 | MIT | Cross-platform UI |
| SkiaSharp / Skia | 3.119.4 | BSD-3-Clause | Raster imaging |
| HarfBuzzSharp | (Avalonia dependency) | MIT | Text shaping |
| Tmds.DBus | 0.95.2 | MIT | D-Bus portal/IPC client |
| .NET runtime | 11.0 | MIT | Self-contained runtime |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | Editor MVVM |
| Newtonsoft.Json | 13.0.4 | MIT | Editor serialization |
| Vortice.Direct2D1/Direct3D11/MediaFoundation | 3.8.3 | MIT | Editor Windows rendering paths (compiled only) |
| Typescript (dev only) | 7.0.2 | Apache-2.0 | Creates a lockfile for the dependency audit |

Upstream ShareX: <https://github.com/ShareX/ShareX> — GPL-3.0.

PaddleOCR and ONNX Runtime license texts are included in the AppImage at
`/usr/share/doc/sharex-linux/`. The full GPL-3.0 text is in `COPYING`. The ShareX source used here is also present under
`vendor/`. ShareX Linux is not affiliated with or endorsed by the ShareX Team.
