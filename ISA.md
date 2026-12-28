# ShareX Linux parity

## Ideal State

**L3 (summit):** A user moving from Windows ShareX 22.5.0 can do everything they did on Windows, on Linux, with the same speed and control — capture, annotate, upload, automate — and nothing feels like a compromise.

**L2:** ShareX Linux reaches feature parity with Windows ShareX 22.5.0 across capture methods, after-capture workflows, the image editor, upload destinations, productivity tools, CLI, and automation — with each gap tracked as a verifiable criterion and no capability silently dropped.

- Capture: region, window, fullscreen, active monitor, scrolling, last region, custom region, screen recording, GIF recording, auto capture — all working on X11 and Wayland.
- After-capture: per-capture chooser, multi-step workflow chains (save → edit → upload → shorten → copy), external tool actions, no implicit network.
- Editor: full ShareX Avalonia annotation toolset wired to the host, including shapes, text, blur, pixelate, crop, and effects.
- Uploads: catbox, 0x0.st, Imgur, custom HTTP, plus cloud storage, FTP/SFTP, and URL shorteners; after-upload tasks supported.
- Productivity tools: color picker, ruler, hash checker, image converter/resizer, QR, and the rest of the Windows toolbox.
- CLI: parity with Windows command-line options, including upload, hotkey, and task execution.

**L1:** Every Windows ShareX 22.5.0 feature is implemented natively on Linux or has a Linux-appropriate equivalent with the same user outcome. Documented limitations remain open parity gaps, not completed features. The shipped AppImage passes the same build, test, and quality gate as 1.0.0, plus new coverage for each added feature. Port code remains open source under GPL-3.0-or-later.

## Milestones

| Milestone | Focus | Status |
|---|---|---|
| M0 (done) | After-capture quick choice (`Ask` opt-in chooser) | ✅ Complete — 90/90 tests, gate green |
| M1 | Screen recording & GIF capture | X11 MP4/GIF recording done for full screen, region, and chosen window, with optional ALSA audio (scope selector, region/window pickers, audio device picker, duration/size caps, Stop-vs-Cancel lifecycle); Wayland recording remains open |
| M2 | Scrolling screenshot capture | In progress: bounded vertical stitching and a user-driven X11 capture flow; automatic scrolling and Wayland remain open |
| M3 | Active monitor / multi-monitor capture | X11 implemented and reviewed (out-of-root skip, per-capture choice); Wayland open |
| M4 | After-capture workflow chains (multi-step tasks) | Implemented: ordered chain in core + Settings checkboxes, tested; Wayland/editor-interactive ordering refinements open |
| M5 | Extended upload destinations (cloud storage, FTP/SFTP, shorteners) | In progress: configurable after-upload actions and is.gd/v.gd/TinyURL/custom shorteners; cloud/FTP/SFTP remain open |
| M6 | Productivity tools (color picker, ruler, hash checker, image tools) | Core+CLI+GUI done (hash, convert, resize, rotate, flip, crop, thumbnail, color sample, combine, split, watermark, beautify); ruler, QR remain open |
| M7 | CLI parity with Windows ShareX | Partial: --hash/--convert/--resize/--rotate/--flip/--crop/--thumbnail/--color added and packaged-tested |

## Acceptance Criteria (per milestone)

Each milestone closes when:

1. **Source coverage** — every new file or change has unit/integration tests in `tests/ShareX.Linux.Core.Tests/` or `tests/ShareX.Linux.Tests/`.
2. **Build** — `dotnet build` 0 warnings, 0 errors for both projects.
3. **Gate** — `bun /Data/Agents-Global/quality/quality-gate.ts` passes 5/5 with 0 blockers/majors.
4. **No regression** — all previously passing tests still pass (baseline: 90 tests from M0).
5. **No implicit network** — no new feature triggers an upload or network request without explicit user action.
6. **GUI smoke** — new UI renders under Xvfb; no crash on open/close.
7. **ISA sync** — criteria added/changed in this ISA match the code in the same turn.

### Current capture slice

- A deliberate Record Screen action on native X11 starts a visible recording session. The UI's MP4/GIF choice controls the output; Stop produces a locally playable file, and Cancel or window shutdown terminates the encoder and discards unfinished output. Only completed output enters the configured library and history. No upload task is inherited from screenshot settings.
- A deliberate scrolling capture assembles successive overlapping views of the same content. In the manual X11 flow, the operator—not synthesized input—scrolls the target. Only an explicitly selected area is included in output; a mismatch is surfaced and cannot silently produce a supposedly complete image. Cancel retains no partial result. Bound frame count and decoded pixels.
- No capture during automated tests on a personal desktop. No Wayland-to-XWayland fallback or unsupported selection modes advertised as working. No new bundled encoder or network requests.
- M3 native X11: capture the monitor under the pointer or pick a named monitor and capture exactly its current bounds. Reuse the existing library, history, and per-capture actions, but do not inherit automatic upload. Reject stale selections without falling back, and keep valid monitors usable if another monitor is outside the root. Wayland remains a separate open gap.
- Recording and screenshot storage: create private temporary files before writing any bytes and remove app-owned screenshot staging on success and failure. Never recursively delete arbitrary directories in the capture library. Enforce both the recording deadline and an in-progress encoder output bound, and do not publish over-limit files.
- Recording lifecycle: require local native X11, bound the wait for encoder diagnostics on exit, keep Stop and Cancel discoverable while recording, and make Stop the explicit commit decision (close after Stop waits for finalization). Library imports must never publish a partial final filename, including across filesystems, and must reject linked descendants of the configured library.

### Current upload slice

- After an explicitly requested upload, a configurable after-upload chain can shorten the URL, copy the result, and open it. Default behavior remains Copy URL so existing configurations do not change. Windows-style `$result`, `$url`, `$shorturl`, `$filepath`, `$filename`, `$filenamenoext`, `$folderpath`, `$foldername`, and `$provider` clipboard/open formats are supported.
- URL shortening supports is.gd, v.gd, TinyURL, and a custom HTTPS endpoint (loopback HTTP only for development/tests). Shortening is an explicit after-upload action or CLI request, never a background request. Redirects are refused, response size is bounded, and both the submitted and returned URLs are validated.
- A shortener failure preserves the original URL, records a warning, and does not turn a successful upload into a failed upload. History keeps both original and shortened URLs when available. The Settings UI exposes the chain, shortener choice, and formats.

## Test Strategy

| Criterion | Falsifier / check |
|---|---|
| Screen recording | Record a timed clip under Xvfb, verify output file exists, has valid codec, correct duration; cancel mid-record leaves no partial file. |
| GIF capture | Record and encode to GIF, verify animated output with multiple frames. |
| Scrolling capture | Scroll a tall window/page, verify single stitched image contains all regions. |
| Capture slice regressions | Check overlap across at least three viewports, identical frames, mismatch and limits. Exercise real encoder stop and cancellation on isolated content; verify committed media/history and absence of partial output. |
| Active monitor | List monitors, capture a specific monitor by index, verify dimensions match that monitor. |
| X11 monitor slice | Test selection from distinct monitor bounds, stale or invalid geometry, X11-only availability, and capture dimensions in isolation. |
| Storage guards | Verify private creation, precise cleanup, and recording size-limit rejection; confirm the native encoder is bounded before output grows without limit. |
| Workflow chains | Configure a chain (save → upload → copy URL), run one capture, verify all steps executed in order without user prompts between steps. |
| Upload destinations | Configure each new uploader, upload a test file, verify URL returned and copied. |
| After-upload + shorteners | Run configured chains with fake HTTP handlers: default copy, shorten → copy/open, custom formats, original-URL fallback, redirect refusal, response caps, and original + shortened history. Exercise `--shorten` end-to-end without a display. |
| Productivity tools | Launch each tool from the UI, verify it performs its function (e.g., color picker returns a color value). |
| CLI parity | Each new CLI flag produces the documented Windows-equivalent behavior. |
| Safety | No feature uploads by default; `AfterCapture = Save` never touches the network. |

## Status

M0: build and unit coverage passed; independent desktop acceptance not recorded. M1 (X11 recording): 183/183 tests, gate 5/5 green, independent review fixes applied (local-display/XWayland guard, bounded pipe drain, private staging, duration/size caps, Stop-vs-Cancel lifecycle, navigation guard). Remaining: Wayland, audio, region/window recording, UI lifecycle tests. M2 (manual scrolling): three-viewport pixel-exact stitch verified under Xvfb; automatic scrolling and Wayland open. M3 (X11 monitor): named and pointer capture pixel-exact under Xvfb; out-of-root monitors skipped; per-capture choice prevents implicit upload; Wayland open. M4 (workflow chains): ordered chain engine + Settings checkboxes, tested. Storage: atomic cross-filesystem import, symlinked-descendant rejection, private staging. M6/M7 partial: FileTools (hash/convert/resize/rotate/flip/crop/thumbnail) and ColorTools (pixel sample) with CLI flags, verified end-to-end on the packaged AppImage (`build/ShareX-Linux-1.0.0-x86_64.AppImage`, self-test PASS, sha256 0856a443…). Remaining Windows parity: Wayland recording/scrolling/monitor, automatic scrolling, QR, ruler, cloud/FTP/SFTP uploaders, full CLI parity, full editor tool wiring, layer photo editor. Done since: X11 audio/region/window recording, last/custom region capture, GUI tools page, combine/split/watermark/beautify, auto capture, icon converter, image comparer, index folder, video tools (thumbnail/convert/trim/GIF), metadata, analyze image; full parity audit in docs/PARITY.md. Reference: [Windows 22.5.0](https://github.com/ShareX/ShareX/tree/v22.5.0).
