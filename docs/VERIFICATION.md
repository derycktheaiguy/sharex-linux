# Verification record

> This describes the earlier shell in `src/`, not the ShareX application in `vendor/`. For the current
> status, see [PARITY.md](PARITY.md).

Environment: Ubuntu 26.10, kernel 7.3.0-11, .NET SDK 11.0.100, Bun 1.4.5,
Xvfb `:77` (1600×1000) for GUI checks, XDG sandbox directories for test state.

## Build and tests

```
dotnet build src/ShareX.Linux/ShareX.Linux.csproj -c Release
Build succeeded. 0 Warning(s), 0 Error(s)

dotnet test tests/ShareX.Linux.Core.Tests/ShareX.Linux.Core.Tests.csproj -c Release
Passed! Failed: 0, Passed: 71, Skipped: 0, Total: 71
```

Coverage includes config round-trip and 0600 permissions, corrupt-config quarantine, atomic
writes, history ordering/limits/URL attachment/pruning, deletion confinement including a symlink
escape attempt, filename tokens and traversal sanitisation, portal URI handling, IPC framing and
malformed/oversized messages, GNOME shortcut planning/escaping, uploader validation, header
injection and redirect refusal, multipart upload through a fake handler, a **real loopback HTTP
multipart upload** (including chunked response), JSON path parsing and malformed JSON, response
caps, capture import and temporary-file cleanup, self-test rendering, and X11 pixel conversion at
16/24/32 bpp, and OCR on a Skia-rendered “ShareX OCR 12345” image (real PP-OCRv6 inference).

## Quality gate

```
bun /Data/Agents-Global/quality/quality-gate.ts --dir . --out /tmp/opencode-quality/sharex-linux-gate.json
PASS typecheck · PASS lint · PASS test · PASS build · PASS audit
PASS · 0 blockers · 0 majors · 0 warnings · 0 unavailable steps
```

Report: `/tmp/opencode-quality/sharex-linux-gate.json` (machine-readable).

## Dependency audit

```
dotnet list src/ShareX.Linux/ShareX.Linux.csproj package --vulnerable --include-transitive
The given project `ShareX.Linux` has no vulnerable packages given the current sources.

dotnet list tests/ShareX.Linux.Core.Tests/... package --vulnerable --include-transitive
The given project `ShareX.Linux.Core.Tests` has no vulnerable packages given the current sources.
```

## Security scan

```
trivy fs --scanners vuln,secret,misconfig .        → 0 vulns, 0 secrets, 0 misconfig
trivy rootfs --scanners vuln,secret,misconfig build/squashfs-root
                                                   → 0 vulns, 0 secrets, 0 misconfig
```

Reports: `build/security/trivy-fs.json`, `build/security/trivy-appimage.json`.

## Binary hardening

```
build/publish/ShareX.Linux: ELF 64-bit LSB pie executable, x86-64, stripped
Type: DYN (Position-Independent Executable)
GNU_RELRO present
GNU_STACK without execute permission
FLAGS: SYMBOLIC BIND_NOW
FLAGS_1: NOW PIE
```

## Clean-checkout gate (release-review blocker remediation)

The release reviewer found that the test `TemporaryCleanupDeletesCacheAndPreservesOutsideFiles`
failed when the checkout lived under `/tmp`, because the cleanup guard accepted any path under the
system temp root. The guard now requires a ShareX namespace (`sharex-linux-*`, `sharex-x11-*`) or
the app cache directory, and the test now also asserts that an unrelated file under `/tmp`
survives.

```
cp source (excluding bin/obj/build/node_modules) → /tmp/sharex-clean-test
cd /tmp/sharex-clean-test
dotnet test … → Passed! 71/71
bun quality-gate.ts --dir . → PASS · 5/5 steps · 0 findings
```

Both the build tree and the clean `/tmp` tree now pass the documented commands.

## AppImage

```
build/ShareX-Linux-1.0.0-x86_64.AppImage
size:   79,677,944 bytes
SHA-256: eadd5cf4b3f87ff4b65bf1eeaa511810eed3fc2bf358a35f47f3f6a9ee221b4a

Corresponding GPL source archive: `build/ShareX-Linux-1.0.0-source.tar.gz`
(SHA-256 recorded in `build/SHA256SUMS`).

./ShareX-Linux-1.0.0-x86_64.AppImage --version
ShareX Linux 1.0.0 (based on ShareX 22.5.0 source, GPL-3.0)

./ShareX-Linux-1.0.0-x86_64.AppImage --self-test
[PASS] config.roundtrip · image.codec · filenames · history.roundtrip ·
       uploaders.validation · capture.portal · editor.assembly · ocr.models ·
       hotkeys.gsettings · package.appimage · disk
[WARN] capture.external (no external tool installed; portal/X11 used)
[SKIP] capture.x11 (headless run has no DISPLAY)
[SKIP] clipboard (headless run has no desktop session)
RESULT: PASS
```

FUSE is available on this machine; the AppImage ran directly. Without FUSE 2,
`--appimage-extract-and-run` is the documented fallback.

## GUI and functional checks (isolated Xvfb)

- Main window, Settings, and History render correctly (screenshots in `docs/screenshots/`); the
  Capture page shows the OCR action and the Settings page offers “OCR text to clipboard”.
- Sidebar active state is the ShareX accent blue for Capture, History and Settings; the Delay
  “seconds” label is vertically centered; the library path renders as `~/Pictures/ShareX`.
- `docs/screenshots/editor.png` is a real capture of a local demo desktop window with two arrows
  and a blur box drawn in the official editor.
- Two fullscreen captures produced `shot_*.png` (1600×1000, mode 0600) in the library and two
  history rows with dimensions, size, time, Edit / Copy path / Upload / Delete actions.
- A second launch exited in under a second with `accepted` and produced no second window, proving
  the instance lock and IPC forwarding.
- `file:///…/sharex.png` was forwarded through IPC and opened the editor
  (`ShareX - Image Editor - 256x256 - sharex.png`).
- `--capture fullscreen` sent through the single-instance socket to the running AppImage opened
  the official editor: `ShareX - Image Editor - 1600x1000 - shot_135532.png`.
- Capture → library → editor flow exercised with the direct X11 backend; the portal was detected
  as available by the self-test.
- Clipboard: a copy-after-capture run was read back with an external tool:
  `xclip -selection clipboard -t image/png -o` returned a valid 1600×1000 PNG.
- OCR: `ShareX.Linux --ocr /tmp/rea/ocr-sample.png` printed `ShareX Linux OCR 2026`, exit 0;
  the xUnit OCR test rendered `ShareX OCR 12345` with Skia and recognized both `ShareX` and
  `12345` through the real PP-OCRv6 models. OCR adds ~30 MB of models and CPU ONNX runtime to
  the AppImage.
- Upload network path: real loopback HTTP server test passed (multipart file field and bytes
  received, returned URL parsed). No third-party upload was performed.

## Review findings remediated

| Finding | Fix |
|---|---|
| Editor Upload sent the pre-edit file | Upload now always encodes the current editor bitmap to the target before sending |
| Save As did not retarget later saves | Save/SaveAs set `ImageFilePath` and clear the dirty flag |
| Two simultaneous launches could both start a GUI | Exclusive runtime lock acquired before `StartGui`; contenders forward to the live socket |
| History deletion could follow a symlinked directory out of the capture root | Every path component is resolved before the containment check; symlink escape test added |
| External-tool screenshots were briefly world-readable in `/tmp` | A 0700 per-capture directory is created; the directory is removed after import |
| X11 `XImage` geometry trusted | Bounded 64-bit allocation/row arithmetic, display/pixel caps and zero-pointer checks |
| Response body had no read deadline | Body read now has its own 120 s linked deadline |
| `%U` desktop Exec passed `file://` URIs the app rejected | Desktop uses `%f`; `file://` URIs are parsed and validated (remote hosts rejected) |
| Temp cleanup had a double-separator bug | Root paths are `TrimEndingDirectorySeparator`-normalised; regression test added |
| Temp cleanup could delete unrelated `/tmp` files | Deletion now requires the app cache or a `sharex-linux-*`/`sharex-x11-*` namespaced temp path |
| OCR could decode a decompression bomb before downscaling | Dimensions are checked with `SKCodec` against a 40-megapixel budget before decode |
| OCR model discovery only accepted the `small` models | Detection/recognition discovery now accepts the official medium/small/tiny names |
| OCR test count | 68 tests: 61 + 7 pixel-budget cases |
| IPv6 loopback was rejected | `[::1]` is accepted as loopback |

## Release review

Independent release review result: **GO**. The only remaining warning is that CI enforcement
("required on default branch") cannot be switched on until the source has a remote; the workflow
and local `scripts/ci.sh` now run restore, warnings-as-errors build, format check, tests, the NuGet
vulnerability audit and a frozen `bun install`.

## Not exercised (and why)

| Area | Reason |
|---|---|
| Live Wayland portal capture | Would capture the real desktop; deliberately not done in this workspace. Availability and integration are checked; the X11 path is exercised end-to-end. |
| Actual third-party upload (Catbox/0x0/Imgur) | Would send data to an external service without a user request. The same code path is covered by the loopback integration test. |
| GNOME shortcut installation | Modifies the user's desktop settings; only performed after explicit confirmation in the UI. The plan and merge logic are unit-tested. |
| Save/Open file dialogs | Require a desktop file chooser; UI paths compiled and visually reviewed, not automated under Xvfb. |
| Editor Save/SaveAs/Upload clicks | Require driving the vendored editor toolbar; the fixed code paths were reviewed but not clicked under Xvfb. |
| Trivy coverage of the bundled .NET runtime/native Skia libs | Trivy enumerates the NuGet/deps metadata; it does not CVE-match the bundled runtime binaries. This gap is stated in `docs/SECURITY.md`. |
