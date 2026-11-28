using System.Text.Json;
using System.Text.Json.Serialization;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;
using SkiaSharp;

namespace ShareX.Linux.Core.Diagnostics;

public enum CheckStatus
{
    Pass,
    Warn,
    Fail,
    Skip,
}

public sealed record CheckResult(string Name, CheckStatus Status, string Detail);

public sealed record SelfTestReport(
    DateTimeOffset GeneratedAt,
    string Version,
    IReadOnlyList<CheckResult> Checks)
{
    [JsonIgnore]
    public bool HasFailure => Checks.Any(c => c.Status == CheckStatus.Fail);

    public string ToText()
    {
        System.Text.StringBuilder builder = new();
        builder.AppendLine(AppInfo.VersionLine);
        builder.AppendLine($"Run at {GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        builder.AppendLine();
        foreach (CheckResult check in Checks)
        {
            string marker = check.Status switch
            {
                CheckStatus.Pass => "[PASS]",
                CheckStatus.Warn => "[WARN]",
                CheckStatus.Fail => "[FAIL]",
                _ => "[SKIP]",
            };
            builder.AppendLine($"{marker,-7} {check.Name}: {check.Detail}");
        }

        builder.AppendLine();
        builder.AppendLine(HasFailure ? "RESULT: FAIL" : "RESULT: PASS");
        return builder.ToString();
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    });
}

public sealed class SelfTestContext
{
    public Func<CancellationToken, Task<bool>>? PortalCheck { get; init; }
    public Func<bool>? EditorCheck { get; init; }
    public Func<bool>? ClipboardCheck { get; init; }
    public Func<bool>? OcrCheck { get; init; }
    public string? AppImagePath { get; init; }
}

public static class SelfTest
{
    public static async Task<SelfTestReport> RunAsync(
        SelfTestContext? context = null,
        CancellationToken cancellationToken = default)
    {
        context ??= new SelfTestContext();
        List<CheckResult> checks = [];
        string temp = Path.Combine(Path.GetTempPath(), "sharex-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        try
        {
            checks.Add(Pass("runtime",
                $"{Environment.OSVersion.VersionString}; {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; .NET {Environment.Version}"));

            checks.Add(CheckConfig(temp));
            checks.Add(CheckImageCodec());
            checks.Add(CheckPatterns());
            checks.Add(CheckHistory(temp));
            checks.Add(CheckUploaders());

            bool portal = false;
            try
            {
                if (context.PortalCheck is not null)
                {
                    portal = await context.PortalCheck(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    portal = await PortalScreenshotBackend.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                checks.Add(new CheckResult("capture.portal", CheckStatus.Warn, "Portal check failed: " + ex.GetType().Name));
            }

            if (portal)
            {
                checks.Add(Pass("capture.portal", "XDG screenshot portal is available."));
            }
            else
            {
                checks.Add(new CheckResult("capture.portal", CheckStatus.Warn,
                    "XDG screenshot portal is not available; external capture tools will be used."));
            }

            string? externalTool = ExternalToolCaptureBackend.FindOnPath("grim")
                ?? ExternalToolCaptureBackend.FindOnPath("spectacle")
                ?? ExternalToolCaptureBackend.FindOnPath("gnome-screenshot")
                ?? ExternalToolCaptureBackend.FindOnPath("scrot")
                ?? ExternalToolCaptureBackend.FindOnPath("import");
            checks.Add(externalTool is null
                ? new CheckResult("capture.external", CheckStatus.Warn, "No external screenshot tool found.")
                : Pass("capture.external", "Found " + Path.GetFileName(externalTool)));

            checks.Add(X11CaptureBackend.IsApplicable()
                ? Pass("capture.x11", "Direct X11 fullscreen capture is available.")
                : new CheckResult("capture.x11", CheckStatus.Skip, "Not an X11 session."));

            checks.Add(context.EditorCheck is null
                ? new CheckResult("editor.assembly", CheckStatus.Skip, "Editor check is only available in the desktop app.")
                : context.EditorCheck()
                    ? Pass("editor.assembly", "ShareX ImageEditor assemblies loaded.")
                    : new CheckResult("editor.assembly", CheckStatus.Fail, "ShareX ImageEditor assemblies are missing."));

            checks.Add(context.OcrCheck is null
                ? new CheckResult("ocr.models", CheckStatus.Skip, "OCR model check is only available in the desktop app.")
                : context.OcrCheck()
                    ? Pass("ocr.models", "PP-OCRv6 detection and recognition models are present.")
                    : new CheckResult("ocr.models", CheckStatus.Fail, "OCR models are missing from the installation."));

            checks.Add(context.ClipboardCheck is null
                ? new CheckResult("clipboard", CheckStatus.Skip, "Clipboard check requires a desktop session.")
                : context.ClipboardCheck()
                    ? Pass("clipboard", "Clipboard service is available.")
                    : new CheckResult("clipboard", CheckStatus.Warn, "Clipboard service is unavailable in this session."));

            checks.Add(ExternalToolCaptureBackend.FindOnPath("gsettings") is null
                ? new CheckResult("hotkeys.gsettings", CheckStatus.Warn, "gsettings not found; GNOME shortcut installation is unavailable.")
                : Pass("hotkeys.gsettings", "gsettings is available for GNOME custom shortcuts."));

            checks.Add(string.IsNullOrEmpty(context.AppImagePath)
                ? new CheckResult("package.appimage", CheckStatus.Skip, "Not running from an AppImage.")
                : Pass("package.appimage", "Running from " + context.AppImagePath));

            checks.Add(CheckDiskSpace());
        }
        finally
        {
            try
            {
                if (Directory.Exists(temp))
                {
                    Directory.Delete(temp, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }

        return new SelfTestReport(DateTimeOffset.Now, AppInfo.Version, checks);
    }

    private static CheckResult CheckConfig(string temp)
    {
        try
        {
            string path = Path.Combine(temp, "config.json");
            var store = new ConfigStore(path);
            AppConfig config = new();
            config.Normalize();
            config.FilenamePattern = "%y%mo%d_%h%mi%s";
            store.Save(config);

            ConfigLoadResult loaded = store.Load();
            bool ok = loaded.Config.FilenamePattern == config.FilenamePattern &&
                      loaded.Config.Uploaders.Count >= 4 &&
                      loaded.Warnings.Count == 0;

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(path);
                ok &= (mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead |
                               UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
            }

            return ok
                ? Pass("config.roundtrip", "Configuration saves, reloads and is owner-only.")
                : new CheckResult("config.roundtrip", CheckStatus.Fail, "Configuration round-trip lost data or permissions.");
        }
        catch (Exception ex)
        {
            return new CheckResult("config.roundtrip", CheckStatus.Fail, ex.Message);
        }
    }

    private static CheckResult CheckImageCodec()
    {
        try
        {
            using var bitmap = new SKBitmap(8, 8);
            bitmap.Erase(new SKColor(200, 30, 30, 255));
            byte[] png = ImageUtil.EncodePng(bitmap);
            using var decoded = SKBitmap.Decode(png);
            return decoded is { Width: 8, Height: 8 }
                ? Pass("image.codec", "PNG encode/decode works (SkiaSharp).")
                : new CheckResult("image.codec", CheckStatus.Fail, "PNG round-trip returned the wrong size.");
        }
        catch (Exception ex)
        {
            return new CheckResult("image.codec", CheckStatus.Fail, ex.Message);
        }
    }

    private static CheckResult CheckPatterns()
    {
        DateTimeOffset stamp = new(2026, 11, 28, 13, 5, 9, TimeSpan.Zero);
        string name = FilenamePattern.Expand("%y%mo%d_%h%mi%s", stamp);
        string path = FilenamePattern.BuildRelativePath("%y-%mo", "../evil/", "png", stamp, 10, 10);
        bool ok = name == "20261128_130509" && !path.Contains("..", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal);
        return ok
            ? Pass("filenames", "Name tokens and traversal sanitisation are correct.")
            : new CheckResult("filenames", CheckStatus.Fail, "Filename pattern produced an unexpected result.");
    }

    private static CheckResult CheckHistory(string temp)
    {
        try
        {
            string path = Path.Combine(temp, "history.json");
            var store = new HistoryStore(path);
            var entry = new HistoryEntry
            {
                FilePath = Path.Combine(temp, "shot.png"),
                Width = 10,
                Height = 10,
                Url = "https://example.invalid/x.png",
                Provider = "test",
            };
            store.Add(entry, 50);
            var reloaded = new HistoryStore(path);
            bool ok = reloaded.Entries.Count == 1 && reloaded.Entries[0].Url == entry.Url;
            return ok
                ? Pass("history.roundtrip", "History persists and reloads.")
                : new CheckResult("history.roundtrip", CheckStatus.Fail, "History did not reload.");
        }
        catch (Exception ex)
        {
            return new CheckResult("history.roundtrip", CheckStatus.Fail, ex.Message);
        }
    }

    private static CheckResult CheckUploaders()
    {
        try
        {
            List<string> errors = [];
            foreach (UploaderSettings uploader in AppConfig.CreateDefaultUploaders().Where(u => u.Id is "catbox" or "0x0"))
            {
                errors.AddRange(UploadService.Validate(uploader));
            }

            UploaderSettings insecure = new()
            {
                Id = "test",
                Endpoint = "http://example.com/upload",
                FieldName = "file",
            };
            bool rejectedHttp = UploadService.Validate(insecure).Count > 0;

            UploaderSettings injected = new()
            {
                Id = "test",
                Endpoint = "https://example.com/upload",
                FieldName = "file",
                HeaderName = "X-Test",
                HeaderValue = "ok\r\nInjected: yes",
            };
            bool rejectedInjection = UploadService.Validate(injected).Count > 0;

            bool ok = errors.Count == 0 && rejectedHttp && rejectedInjection;
            return ok
                ? Pass("uploaders.validation", "Built-in endpoints are valid; insecure URLs and header injection are rejected.")
                : new CheckResult("uploaders.validation", CheckStatus.Fail,
                    $"errors={errors.Count} rejectedHttp={rejectedHttp} rejectedInjection={rejectedInjection}");
        }
        catch (Exception ex)
        {
            return new CheckResult("uploaders.validation", CheckStatus.Fail, ex.Message);
        }
    }

    private static CheckResult CheckDiskSpace()
    {
        try
        {
            string root = Path.GetPathRoot(AppPaths.Home) ?? "/";
            var drive = new DriveInfo(root);
            long freeMb = drive.AvailableFreeSpace / (1024 * 1024);
            return freeMb > 100
                ? Pass("disk", $"{freeMb} MB free on {root}.")
                : new CheckResult("disk", CheckStatus.Warn, $"Only {freeMb} MB free on {root}.");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return new CheckResult("disk", CheckStatus.Warn, "Disk space could not be read.");
        }
    }

    private static CheckResult Pass(string name, string detail) => new(name, CheckStatus.Pass, detail);
}
