<p align="center">
  <img src="docs/screenshots/banner.jpg" alt="ShareX-Linux: open-source screen capture and sharing" width="100%">
</p>

<h1 align="center">ShareX Linux</h1>

<p align="center">
  Capture, record, edit and share your screen: a community Linux port of ShareX 22.5.0.
</p>

<p align="center">
  <a href="https://github.com/derycktheaiguy/sharex-linux/actions/workflows/ci.yml"><img src="https://github.com/derycktheaiguy/sharex-linux/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI status"></a>
  <a href="COPYING"><img src="https://img.shields.io/badge/license-GPL--3.0--or--later-blue" alt="License: GPL-3.0-or-later"></a>
</p>

[ShareX](https://github.com/ShareX/ShareX) is a free, open-source tool for taking screenshots,
recording the screen, editing the result and sending it wherever you need it. This project runs that
same application on Linux. It keeps the ShareX 22.5.0 interface, settings, editors and tools, and
replaces the parts that depended on Windows.

> [!IMPORTANT]
> **ShareX now has official Linux builds.** The ShareX Team publishes them as development builds at
> [ShareX/DevBuilds](https://github.com/ShareX/DevBuilds/releases/latest). This repository is a
> separate, unofficial port. It is not affiliated with or endorsed by the ShareX Team. If you want
> the version supported by the people who make ShareX, use theirs.

**Contents:** [Status](#status) · [Features](#features) · [Install](#install) ·
[Walkthrough](#walkthrough) · [Command line](#command-line) · [Your files](#where-your-files-are-kept) ·
[How it works](#how-the-port-works) · [Contributing](#contributing) · [Credits](#credits)

![The ShareX main window running on Linux](docs/screenshots/main.png)

## Status

**In development. There is no packaged release yet, so you build it yourself.**

| Environment | State |
|---|---|
| X11 | Capture, recording, hotkeys, clipboard and uploads tested in the running app |
| Wayland (GNOME, KDE and others) | Written but not yet tested on a real desktop |
| Processor | x86_64 only |

[docs/PARITY.md](docs/PARITY.md) lists every feature and separates what has been tested from what has
only been opened.

## Features

- **Capture** the whole screen, a window, a region or a scrolling page.
- **Record** the screen as a video or GIF.
- **Edit** with the image editor for quick annotations, or the photo and pixel editors for detailed work.
- **Automate** what follows each capture: save, copy, make a thumbnail, run another program, upload.
- **Upload** to your own server with a custom uploader or FTP. ShareX's built-in upload services are
  included, but have not been tested on Linux.
- **Use the toolbox**: text recognition (OCR), color picker, ruler, QR codes, hash checker, image and
  video converters, and more.

![The photo editor](docs/screenshots/editor.png)

## Install

You need Git and the [.NET 11 SDK](https://dotnet.microsoft.com/download). Recording and the video
tools also need `ffmpeg`. On Ubuntu or Debian:

```bash
sudo apt install git ffmpeg
```

Download, build and start ShareX:

```bash
git clone https://github.com/derycktheaiguy/sharex-linux.git
cd sharex-linux
dotnet build vendor/ShareX -c Release
dotnet vendor/ShareX/bin/Release/net11.0/ShareX.dll
```

The main window shown above opens.

<details>
<summary><b>Build an AppImage</b> (one file that runs without installing .NET)</summary>

You also need `mksquashfs` (package `squashfs-tools`) and
[appimagetool](https://github.com/AppImage/appimagetool/releases).

```bash
APPIMAGETOOL=/path/to/appimagetool ./build-appimage.sh
./build/ShareX-Linux-2.0.0-x86_64.AppImage
```

If your system does not have FUSE, add `--appimage-extract-and-run` to the second command.

</details>

## Walkthrough

### 1. Take your first screenshot

Press **Ctrl + Print Screen** and drag over part of the screen. By default, ShareX saves the image and
copies it to the clipboard, ready to paste. The capture also appears in the main window.

| Hotkey | Action |
|---|---|
| Ctrl + Print Screen | Capture a region |
| Print Screen | Capture the entire screen |
| Alt + Print Screen | Capture the active window |
| Shift + Print Screen | Start or stop a video recording |
| Ctrl + Shift + Print Screen | Start or stop a GIF recording |

Change these under **Hotkey settings**. If a key does nothing, your desktop may already use it for its
own screenshot tool. On Wayland, your desktop may ask for permission first.

### 2. Record the screen

Press **Shift + Print Screen** and select an area to start recording. Press it again to stop. The video
is saved with your screenshots.

### 3. Edit an image

Open **Tools** and choose **Image editor** to add arrows, text, shapes or blur. Choose **Photo editor**
for layers, brushes and adjustments.

### 4. Choose what happens after a capture

Open **After capture tasks** and turn on the steps you want. For example, you can save the image, make a
thumbnail and upload it. To run your own program, add it as an action under **Task settings**. You can
enter a program by name, such as `gimp`.

### 5. Share it

1. Open **Destination settings** and set up your account or server.
2. Pick that service under **Destinations**.
3. Turn on the upload step under **After capture tasks**.

Your next capture is uploaded and its link is copied, ready to paste. **After upload tasks** controls what
happens to the link.

## Command line

Add an action name to start it directly. This is also useful for binding ShareX to your desktop's own
keyboard shortcuts. From the repository folder:

```bash
# Capture the entire screen
dotnet vendor/ShareX/bin/Release/net11.0/ShareX.dll -PrintScreen

# Open an image in the photo editor (use the full path)
dotnet vendor/ShareX/bin/Release/net11.0/ShareX.dll -PhotoEditor "$HOME/Pictures/example.png"
```

If ShareX is already running, the command is passed to it. Other names include `-RectangleRegion`,
`-ScreenRecorder`, `-OCR` and `-ColorPicker`. The full list is `HotkeyType` in
[vendor/ShareX/Enums.cs](vendor/ShareX/Enums.cs).

> [!WARNING]
> A file path without an action name **uploads that file** to your selected destination.

## Where your files are kept

Settings, history and screenshots are in the `ShareX` folder inside your Documents folder.

Upload passwords and tokens are encrypted with a key in `~/.config/ShareX/secret.key`. Back up that key
together with your settings, because the saved passwords cannot be read without it.

## How the port works

The ShareX source is in [`vendor/`](vendor). Its interface already runs on Linux through Avalonia, so
the port replaces what sits underneath:

| Windows feature | On Linux |
|---|---|
| Screen capture and hotkeys | X11, or desktop portals on Wayland |
| Screen recording | FFmpeg on X11, GStreamer and PipeWire on Wayland |
| Protected passwords | AES-256-GCM with a key only your user can read |
| Startup and file types | Standard desktop entries |

Commit `0b5217a` holds the imported source. To see everything the port changed since then:

```bash
git diff 0b5217a -- vendor
```

## Contributing

The most useful help right now is testing on a real Wayland desktop.

- **Found a problem?** [Open an issue here](https://github.com/derycktheaiguy/sharex-linux/issues) with
  your distribution, desktop, X11 or Wayland, and the steps to repeat it. Please do not report problems
  with this port to the ShareX Team.
- **Changing code?** Run `scripts/ci.sh` before opening a pull request. It builds the app and runs the
  same tests as CI.

## Credits

**ShareX is the work of the [ShareX Team](https://github.com/ShareX/ShareX) and its
[contributors](https://github.com/ShareX/ShareX/graphs/contributors).** It is led by
[Jaex](https://github.com/Jaex) and [McoreD](https://github.com/McoreD). They designed and built the
application, editors, tools and uploaders you see here, and they chose to share them as open source. This
port would not exist without them. Please consider
[supporting ShareX](https://getsharex.com/donate).

The Linux port is by [derycktheaiguy](https://github.com/derycktheaiguy). Its code, tests and
documentation were written with substantial help from Claude, an AI model made by Anthropic. See
[CREDITS.md](CREDITS.md) for details.

## License

[GPL-3.0-or-later](COPYING), like ShareX itself. Other components are listed in
[docs/THIRD_PARTY.md](docs/THIRD_PARTY.md).
