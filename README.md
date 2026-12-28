<p align="center">
  <img src="docs/screenshots/banner.jpg" alt="ShareX-Linux: open-source screen capture and sharing" width="100%">
</p>

# ShareX Linux

An unofficial, native Linux port of **ShareX 22.5.0**, shipped as a self-contained AppImage for Ubuntu.
It reuses the **official ShareX Avalonia image editor** for annotation and adds native Linux screen
capture, history, clipboard and HTTPS uploads.

> ShareX Linux is not affiliated with or endorsed by the ShareX Team. It is built from the
> GPL-3.0 ShareX source and is distributed under **GPL-3.0-or-later**. See `COPYING` and
> `docs/THIRD_PARTY.md`.

![The ShareX editor with a real desktop window, two arrows and a blur box](docs/screenshots/editor.png)

*A local dashboard window captured with ShareX Linux and annotated in the official ShareX editor —
two arrows and a blur box, all drawn with the editor's own tools.*

More screenshots: [shell](docs/screenshots/main.png) · [history](docs/screenshots/history.png) ·
[settings](docs/screenshots/settings.png)

---

## What it does

| Capability | Implementation |
|---|---|
| Region / window capture | XDG Desktop Portal `org.freedesktop.portal.Screenshot` (system capture overlay) |
| Fullscreen capture | Portal, with a dependency-free X11 `XGetImage` fallback for X11 sessions |
| Annotate / crop / effects | Official ShareX Avalonia `ShareX.ImageEditor` (rectangles, arrows, text, blur, crop, undo, …) |
| OCR | Official ShareX PP-OCRv6 detection + recognition ONNX models on the CPU ONNX runtime; text copied to the clipboard |
| Clipboard | Avalonia clipboard with `wl-copy` / `xclip` fallback; verified with an external clipboard read |
| Local library | `~/Pictures/ShareX`, ShareX-style name tokens (`%y-%mo-%d_%h-%mi-%s`), atomic owner-only writes |
| History | Atomic JSON history with thumbnails, open, copy path, upload, copy URL, delete |
| Uploads | Catbox, 0x0.st, Imgur (client ID), custom multipart HTTPS endpoint; URL copied on success |
| Pin to screen | Borderless always-on-top image window |
| Global shortcuts | Optional GNOME custom shortcuts that call the app CLI (explicit confirmation required) |
| CLI | `--capture region\|window\|fullscreen`, `--ocr <image>`, `--show`, `--self-test [--json]`, `--version` |
| Single instance | Private Unix socket (`$XDG_RUNTIME_DIR`, mode 0600) command forwarding |

**Deliberately out of scope in 1.0.0:** screen recording, GIF capture, scrolling capture,
QR tools, photo/pixel editors and the ShareX video tools. OCR *is* included (offline, ~30 MB
of models, English + multilingual recognition with no language picker). The Windows binary's bundled
`ffmpeg.exe` is not used by this Linux build; the PaddleOCR models are.

---

## Install and run

```bash
chmod +x ShareX-Linux-1.0.0-x86_64.AppImage
./ShareX-Linux-1.0.0-x86_64.AppImage
```

Corresponding GPL source archive: `build/ShareX-Linux-1.0.0-source.tar.gz`.
Checksums for both files: `build/SHA256SUMS`.

Type-2 AppImages need FUSE 2 on many Ubuntu installs. If `libfuse2` is not installed, run:

```bash
./ShareX-Linux-1.0.0-x86_64.AppImage --appimage-extract-and-run
```

Optional GNOME shortcuts: **Settings → Install GNOME shortcuts**. This adds four
`org.gnome.settings-daemon.plugins.media-keys` custom shortcuts (region, window, fullscreen, editor)
and preserves every existing custom shortcut. It changes desktop settings only after the
confirmation dialog.

Configuration lives at `~/.config/sharex-linux/config.json` (mode 0600). Images live under the
configured library folder and are **never uploaded automatically**.

### Uninstall, backup and restore

The AppImage is self-contained; removing the `.AppImage` file removes the program. User data is
kept separately:

| Path | Contents | Backup |
|---|---|---|
| `~/.config/sharex-linux/config.json` | settings + upload secrets (0600) | copy while the app is closed |
| `~/.local/share/sharex-linux/history.json` | capture history index | copy with config |
| `~/Pictures/ShareX` (or the configured library) | captured images | copy normally |
| `~/.local/share/sharex-linux/logs/app.log` | diagnostics (no secrets) | optional |

Restore: stop the app, copy the files back to the same paths (keep `config.json` mode 0600), then
start the app. A corrupt config is quarantined as `config.json.corrupt-<timestamp>` and defaults
are restored; history corruption falls back to an empty history without deleting images.

To uninstall completely: delete the AppImage, `~/.config/sharex-linux`,
`~/.local/share/sharex-linux`, and any library images you no longer want. No system service,
package, or autostart entry is installed; GNOME shortcuts must be removed manually in
**Settings → Keyboard → Custom Shortcuts** if you installed them.

---

## Build from source

Requirements: .NET 11 SDK, `bun` (quality gate only), `mksquashfs`, and `appimagetool`.

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet restore src/ShareX.Linux/ShareX.Linux.csproj
dotnet build src/ShareX.Linux/ShareX.Linux.csproj -c Release
dotnet test tests/ShareX.Linux.Core.Tests/ShareX.Linux.Core.Tests.csproj -c Release
APPIMAGETOOL=/path/to/appimagetool ./build-appimage.sh
```

`build-appimage.sh` performs a self-contained `linux-x64` publish, assembles the AppDir, fixes
permissions, and writes `build/ShareX-Linux-1.0.0-x86_64.AppImage` plus a SHA-256 file. The build
is functionally reproducible; the final bytes are not deterministic because `appimagetool` embeds
a downloaded runtime and `mksquashfs` records timestamps.

Runtime libraries on a standard Ubuntu GNOME desktop are already present: `libx11-6`,
`libxkbcommon0`, `libwayland-client0`, `libgl1`, `libfontconfig1`, `libfreetype6`, `libpng16-16`,
`zlib1g`, `libdbus-1-3`. The AppImage bundles .NET, Avalonia, Skia and HarfBuzz.

---

## Verification evidence

Executed in this workspace on Ubuntu 26.10 / .NET 11.0.100 / Xvfb display `:77`:

- `dotnet build` — **0 warnings, 0 errors**
- `dotnet test` — **71/71 passed**, including OCR on a rendered image
- `quality-gate.ts` — **PASS**, 5/5 steps, 0 blockers/majors/warnings/unavailable
- `dotnet list package --vulnerable --include-transitive` — no vulnerable packages (app and tests)
- `trivy` vuln/secret/misconfig scans — see `docs/VERIFICATION.md` and `build/security/`
- AppImage `--self-test` — **PASS** (includes `package.appimage`)
- GUI smoke test — main window, Settings, History and the official editor rendered under Xvfb
- End-to-end capture — `--capture fullscreen` through the single-instance socket produced
  `shot_*.png` in the library and opened the ShareX editor (`ShareX - Image Editor - 1600x1000 - …`)
- Clipboard — after a copy-after-capture run, `xclip -selection clipboard -t image/png -o`
  returned a valid 1600×1000 PNG

Screenshots: `docs/screenshots/`.

---

## Security posture

- Screen capture only happens after a button, shortcut or explicit CLI/IPC command.
- On Wayland the app uses the portal's consent UI; it cannot silently capture the screen.
- Upload endpoints must be **HTTPS**; plain HTTP is allowed only for loopback development hosts.
- HTTP redirects are refused, so a compromised uploader cannot redirect the file to another host.
- Header names are validated as HTTP tokens, line breaks are rejected, and restricted headers
  (`Host`, `Content-Length`, `Content-Type`, `Transfer-Encoding`, `Connection`) cannot be overridden.
- Responses are capped at 1 MiB; upload size is enforced before opening the socket.
- Upload secrets are stored only in the 0600 config file, masked in the UI, never logged, and
  redacted from diagnostics.
- IPC socket and config files are owner-only; IPC commands are validated and cannot execute a shell.
- No `eval`, no shell interpolation; external tools are started with argument arrays.
- All third-party runtime components are pinned and were checked for known vulnerabilities.
- CI (`.github/workflows/ci.yml`) runs the same build, format check, tests and NuGet vulnerability audit on
  push and pull request; the full local quality gate is documented in `docs/VERIFICATION.md`.

Known limitations and the remaining trust boundary are documented in `docs/SECURITY.md`.

---

## Repository layout

```
src/ShareX.Linux.Core/        config, history, filenames, uploads, capture backends, IPC, self-test
src/ShareX.Linux/             Avalonia desktop shell, official editor host, views
tests/ShareX.Linux.Core.Tests/ 71 unit/integration tests (includes real ONNX OCR)
vendor/ShareX.Avalonia/       official ShareX 22.5.0 Avalonia components (GPL-3.0)
vendor/ShareX.ImageEditor/    official ShareX 22.5.0 image editor (GPL-3.0)
vendor/ShareX.Icons/          official ShareX icon resources (GPL-3.0)
docs/                         reverse-engineering report, verification, security notes
build/                        publish output, AppDir, final AppImage, scan reports
```

## License

GPL-3.0-or-later. The full text is in `COPYING`. Upstream: <https://github.com/ShareX/ShareX>.
