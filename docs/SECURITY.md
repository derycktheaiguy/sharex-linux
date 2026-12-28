# Security notes and threat model

> This describes the earlier shell in `src/`, not the ShareX application in `vendor/`. For the current
> status, see [PARITY.md](PARITY.md).

## Trust boundaries

| Boundary | Design |
|---|---|
| Screen capture | Only after user action. Wayland uses the XDG portal consent UI; X11 fallback reads the root window on X11 sessions only. |
| Config and secrets | `~/.config/sharex-linux/config.json`, mode 0600, written through an atomic owner-only temp file. Secrets are masked in the UI and never logged. |
| IPC | Unix socket in `$XDG_RUNTIME_DIR` (or a 0700 fallback), mode 0600. Commands are JSON, bounded to 4 KiB, and validated; no shell execution. |
| OCR | Fully offline CPU inference; models are read-only files shipped in the AppImage; no image or result leaves the machine unless the user uploads it. |
| Uploads | HTTPS required; HTTP only for loopback hosts. Redirects refused. Header names validated; CR/LF rejected. Restricted headers blocked. File size and response size capped. |
| External tools | Started with `ProcessStartInfo.ArgumentList` only; no shell interpolation. |
| Image files | Imported with a unique destination, mode 0600, inside the configured library. History deletion resolves symlinks component-by-component and is confined to the configured capture root. |
| Temporary captures | External-tool captures are written inside a 0700 per-capture temp directory, then imported and the directory is removed. Portal cache/temp sources are removed after import. |
| Single instance | An exclusive runtime lock prevents two GUIs from writing config/history; contenders forward to the live socket. |
| Logs | `~/.local/share/sharex-linux/logs/app.log` (0600); messages only, no secrets or upload payloads. |

## Deliberate limitations

- **Wayland portal dependence.** On GNOME Wayland the app cannot draw its own region overlay; the
  system portal owns selection. This is a platform security feature, not a bug.
- **X11 fallback is fullscreen-only.** The root-window capture cannot see native Wayland windows.
- **Clipboard paste from other apps** is limited: the editor's synchronous `GetImage()` receives
  the last image this app placed. Copy-to-clipboard is fully functional and externally verified.
- **GNOME shortcuts** modify user settings only after explicit confirmation and preserve existing
  custom shortcut entries.
- **AppImage/FUSE.** Type-2 AppImages need libfuse2; `--appimage-extract-and-run` is the fallback.
- **Not audited by a third party.** The security scan below is automated; it is not a penetration test.
- **Bundled runtime not CVE-matched by Trivy.** Trivy reports cover NuGet dependency metadata
  (`Directory.Packages.props`, `*.deps.json`), not the bundled .NET 11 runtime or native
  SkiaSharp/HarfBuzz/ONNX Runtime binaries. Track the .NET 11 runtime against Microsoft advisories when
  rebuilding; the runtime version is recorded in the verification log.

## Automated checks run

- `dotnet list package --vulnerable --include-transitive` — no vulnerable packages.
- Trivy filesystem scan (`vuln,secret,misconfig`) on source and AppDir.
- Quality gate secret/pattern scan.
- Hardening inspection of the published ELF and AppImage runtime (see `docs/VERIFICATION.md`).

## Reporting

This is a local project; no network service is exposed by the app. For issues in this port, file
them in the project's issue tracker. For upstream ShareX vulnerabilities, contact the ShareX Team.
