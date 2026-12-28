<p align="center">
  <img src="docs/screenshots/banner.jpg" alt="ShareX-Linux: open-source screen capture and sharing" width="100%">
</p>

# ShareX Linux

An unofficial Linux port of [ShareX](https://github.com/ShareX/ShareX) 22.5.0: screen capture,
file sharing and productivity tools.

This is the ShareX application itself, with its Windows-specific parts replaced by Linux ones, so
the menus, settings, editors and tools match the Windows version.

> ShareX Linux is not affiliated with or endorsed by the ShareX Team. Please report problems with
> the Linux version here, not to the ShareX project.

**Status: in development.** Capture, hotkeys and settings run on X11. Wayland and recording still
need testing. See [docs/PARITY.md](docs/PARITY.md) for the status of each feature.

## Default hotkeys

| Hotkey | Action |
|---|---|
| Ctrl + Print Screen | Capture region |
| Print Screen | Capture entire screen |
| Alt + Print Screen | Capture active window |
| Shift + Print Screen | Start or stop screen recording |
| Ctrl + Shift + Print Screen | Start or stop GIF recording |

## Run

```bash
chmod +x ShareX-Linux-2.0.0-x86_64.AppImage
./ShareX-Linux-2.0.0-x86_64.AppImage
```

If FUSE is not available, add `--appimage-extract-and-run`. Video tools need `ffmpeg`
(`sudo apt install ffmpeg`).

Settings, history and screenshots are kept in `ShareX` inside your Documents folder. Uploader
secrets are encrypted with a key in `~/.config/ShareX/secret.key`. Back up that key together with
your settings, because the secrets cannot be read without it.

## Build

Requires the .NET 11 SDK, `mksquashfs` and `appimagetool`.

```bash
dotnet build vendor/ShareX -c Release
dotnet test tests/ShareX.Integration.Tests -c Release
APPIMAGETOOL=/path/to/appimagetool ./build-appimage.sh
```

## Credits

ShareX is made by the [ShareX Team](https://github.com/ShareX/ShareX/graphs/contributors). The Linux
port is by [derycktheaiguy](https://github.com/derycktheaiguy) with AI assistance from Claude. See
[CREDITS.md](CREDITS.md).

## License

GPL-3.0-or-later. See `COPYING` and [docs/THIRD_PARTY.md](docs/THIRD_PARTY.md).
