# ShareX 22.5.0 → ShareX Linux parity audit

Source of truth for the Windows feature list: ShareX 22.5.0 `README.md` (GitHub `v22.5.0`) plus the
vendored editor. Status is what the Linux tree actually implements today, verified by reading the code
and running the test suite. "Gap" means not implemented on Linux.

Legend: ✅ implemented · ◐ partial · ❌ gap

## Capture

| Feature | Status | Where |
|---|---|---|
| Fullscreen capture | ✅ | Portal / X11 root (`X11CaptureBackend`) |
| Active window capture | ✅ | Portal window overlay |
| Active monitor capture | ✅ | X11 monitor picker (`X11CaptureBackend.Monitors.cs`) |
| Region capture | ✅ | Portal overlay |
| Scrolling screenshot capture | ◐ | Manual X11 stitching (`ScrollingStitcher`); automatic scrolling is a gap |
| Last region capture | ✅ | `AppConfig.LastRegion` + `CaptureService.CaptureRegionRectAsync` |
| Custom region capture | ✅ | `AppConfig.CustomRegion` + Capture page buttons |
| Screen recording | ✅ | X11 MP4 via ffmpeg, full screen / region / window, optional ALSA audio |
| GIF screen recording | ✅ | X11 GIF via ffmpeg |
| Auto capture | ✅ | Capture page timer (interval in `AppConfig.AutoCaptureIntervalSeconds`) |
| Wayland capture/recording | ◐ | Portal screenshots work; recording/scrolling/monitor require native X11 |

## After-capture tasks

| Task | Status | Notes |
|---|---|---|
| Copy to clipboard | ✅ | `AfterCaptureAction.Copy` |
| Save to file | ✅ | Always saved into the library |
| Open in image editor | ✅ | Official `ShareX.ImageEditor` host |
| Open in photo editor | ❌ | Layer photo editor not ported |
| Upload | ✅ | Active uploader |
| Print | ❌ | No print path |
| Show in folder | ✅ | `xdg-open` on the library folder |
| Run custom action | ❌ | No custom action runner |
| Scan QR code | ❌ | QR tool missing |
| Recognize text (OCR) | ✅ | PP-OCRv6 ONNX offline |

## Image editor & annotation

✅ Official ShareX 22.5.0 Avalonia `ShareX.ImageEditor` is hosted unchanged: shapes, arrows, text,
speech balloons, step numbers, images, blur, pixelate, crop, undo/redo, etc. Editor host callbacks are
wired (`MainWindow.Editor.cs`).

## Productivity tools (Windows Tools menu)

| Tool | Status | Notes |
|---|---|---|
| Color picker / screen color picker | ◐ | Image pixel sample (`ColorTools`, `--color`, Tools page); interactive on-screen picker is a gap |
| Mouse highlighter | ❌ | — |
| Pin to screen | ✅ | `PinWindow` |
| Ruler | ❌ | — |
| Background remover | ❌ | — |
| Icon converter | ✅ | `FileTools.ConvertToIcon` |
| Image beautifier | ✅ | `FileTools.BeautifyImage` |
| Image combiner | ✅ | `FileTools.CombineImages` |
| Image comparer | ✅ | `FileTools.CompareImages` |
| Image converter | ✅ | `FileTools.ConvertImage` |
| Image effects | ◐ | Editor has the official effects; Tools-menu effects list is partial |
| Image resizer | ✅ | `FileTools.ResizeImage` |
| Image splitter | ✅ | `FileTools.SplitImage` |
| Image thumbnailer | ✅ | `FileTools.ThumbnailImage` |
| Image viewer | ❌ | — |
| Image watermark | ✅ | `FileTools.WatermarkImage` |
| Photo editor | ❌ | Layer-based editor not ported |
| Animated GIF maker | ✅ | `VideoTools.CreateGif` (video → GIF) |
| Animated GIF trimmer | ❌ | — |
| Video converter | ✅ | `VideoTools.ConvertVideo` |
| Video player | ❌ | — |
| Video thumbnailer | ✅ | `VideoTools.ExtractThumbnail` |
| Video trimmer | ✅ | `VideoTools.TrimVideo` |
| Analyze image | ✅ | `FileTools.AnalyzeImage` |
| Hash checker | ✅ | `FileTools.ComputeHashes` |
| Index folder | ✅ | `FileTools.BuildIndexHtml` |
| Metadata | ✅ | `FileTools.ReadMetadata` |
| OCR | ✅ | `OcrService` |
| QR code | ❌ | needs QR encoder |
| Remote storage browser | ❌ | — |
| Borderless window | ❌ | — |
| Clipboard viewer | ❌ | — |
| Inspect window | ❌ | — |
| Monitor test | ❌ | — |
| Network monitor | ❌ | — |

## File sharing / upload destinations

✅ catbox, 0x0.st, Imgur, custom HTTP multipart (`UploadService`, `AppConfig.Uploaders`).
✅ URL shorteners: is.gd, v.gd, TinyURL, custom (`UrlShortenerService`).
✅ After-upload: shorten URL, copy URL, open URL, Windows-style `$result/$url/$shorturl/...` formats.
❌ Built-in cloud storage (Amazon S3, Google Cloud Storage, Cloudflare R2), FTP/SFTP, WebDAV.
❌ After-upload "show QR code".

## Workflows & hotkeys

✅ After-capture chains and after-upload chains (`AfterCaptureDispatcher`, `AfterUploadDispatcher`).
✅ GNOME custom shortcuts wired to the CLI (`GnomeShortcutInstaller`).
◐ Per-capture hotkey set is limited to region/window/fullscreen/editor shortcuts.
❌ Custom actions (external command per capture).

## CLI

✅ `--capture`, `--show`, `--self-test`, `--ocr`, `--hash`, `--convert`, `--resize`, `--rotate`,
`--flip`, `--crop`, `--thumbnail`, `--color`, `--shorten`, `--combine`, `--split`, `--watermark`,
`--beautify`, `--version`, `--help`, plus `<image>` to open the editor.
❌ Windows CLI flags not mirrored (upload/clipboard/pin/workflow/preset switches).

## Verified baseline

- `dotnet test`: full suite green (with `SHAREX_TEST_FFMPEG` set to a real ffmpeg).
- `quality-gate.ts`: PASS 5/5, 0 blockers.
