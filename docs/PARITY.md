# ShareX 22.5.0 on Linux: parity status

The Linux version runs the ShareX 22.5.0 application itself (`vendor/ShareX` and its libraries),
with the Windows-specific parts replaced. Features are therefore present by default. This page
records which ones have been tested on Linux.

- **Tested**: used in the running app, with the result checked.
- **Opens**: the window opens and draws correctly. Its function has not been tested on Linux.
- **Pending**: port work is not merged or not tested yet.

All tests so far ran on X11 (Xvfb with Openbox). **Wayland is untested.**

| Area | Status | Notes |
|---|---|---|
| Main window, menus | Tested | |
| Capture entire screen, active window, region | Tested | X11 |
| Default hotkeys | Tested | X11: all five register, the three capture hotkeys were triggered |
| Capture and hotkeys on Wayland | Pending | Uses desktop portals |
| Save to file | Tested | Image files checked |
| Copy image or URL to clipboard | Tested | X11, read back from another program |
| Scrolling capture | Pending | |
| Screen recording, GIF recording | Pending | |
| Application, task, hotkey, destination and custom uploader settings | Opens | |
| History, image history, stats | Tested | Show real captures |
| Custom uploader | Tested | File upload to a local test server, received file identical |
| Built-in upload services | Pending | None tested against the real service |
| Command line | Tested | File upload and `-PrintScreen`, passed to the running app |
| Encrypted uploader secrets | Tested | AES-256-GCM, key readable only by the user |
| Single instance | Tested | |
| Start at login, file types, file manager menus | Tested | Entries checked, menus not clicked in a file manager |
| Printing, sounds | Pending | Tested only with stand-in programs |
| Color picker | Opens | |
| Background remover, mouse highlighter, inspect window | Pending | |
| Video player, video trimmer, GIF trimmer | Pending | |
| Pin to screen, measure, ruler, screen color picker, analyze image | Pending | |
| Image editor, photo editor, pixel editor | Opens | |
| Image beautifier, effects, viewer, metadata, index folder | Opens | File picker shown |
| Icon converter, combiner, comparer, converter, resizer, splitter, thumbnailer, watermark | Opens | |
| GIF maker, video converter, video thumbnailer | Opens | Need `ffmpeg` |
| Hash checker, QR code, borderless window, clipboard viewer, monitor test | Opens | |
| OCR | Opens | Region selection shown |
| Remote storage browser | Opens | Asks for a configured server |
| Network monitor | Tested | Reports live latency |
| AppImage | Tested | Starts on X11 and shows the main window |
