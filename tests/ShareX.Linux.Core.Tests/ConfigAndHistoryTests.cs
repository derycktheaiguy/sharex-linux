using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Tests;

public sealed class ConfigAndHistoryTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sharex-tests-" + Guid.NewGuid().ToString("N"));

    public ConfigAndHistoryTests()
    {
        Directory.CreateDirectory(_temp);
    }

    [Fact]
    public void ConfigRoundTripsAndIsPrivate()
    {
        string path = Path.Combine(_temp, "config.json");
        var store = new ConfigStore(path);
        AppConfig config = new()
        {
            FilenamePattern = "%y%mo%d_%h%mi%s",
            AfterCapture = AfterCaptureAction.Upload,
            ActiveUploaderId = "0x0",
        };
        store.Save(config);

        ConfigLoadResult loaded = store.Load();
        Assert.Empty(loaded.Warnings);
        Assert.Equal(config.FilenamePattern, loaded.Config.FilenamePattern);
        Assert.Equal(AfterCaptureAction.Upload, loaded.Config.AfterCapture);
        Assert.Equal("0x0", loaded.Config.ActiveUploaderId);

        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            Assert.True((mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0);
        }
    }

    [Fact]
    public void CorruptConfigFallsBackToDefaultsAndIsQuarantined()
    {
        string path = Path.Combine(_temp, "config.json");
        File.WriteAllText(path, "{ this is not json");
        var store = new ConfigStore(path);

        ConfigLoadResult result = store.Load();
        Assert.Contains(result.Warnings, w => w.Contains("defaults", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("%y-%mo-%d_%h-%mi-%s", result.Config.FilenamePattern);
        Assert.NotEmpty(Directory.GetFiles(_temp, "config.json.corrupt-*"));
    }

    [Fact]
    public void ConfigNormalizeClampsAndRestoresUploaders()
    {
        AppConfig config = new()
        {
            HistoryLimit = 1,
            FilenamePattern = " ",
            Uploaders = [],
            ActiveUploaderId = "missing",
        };
        config.Normalize();

        Assert.Equal(10, config.HistoryLimit);
        Assert.Equal("%y-%mo-%d_%h-%mi-%s", config.FilenamePattern);
        Assert.Contains(config.Uploaders, u => u.Id == "catbox");
        Assert.Contains(config.Uploaders, u => u.Id == "custom");
        Assert.NotEqual("missing", config.ActiveUploaderId);
    }

    [Fact]
    public void RedactedConfigHidesSecrets()
    {
        AppConfig config = new();
        config.FindUploader("imgur")!.HeaderValue = "Client-ID super-secret";
        string json = ConfigStore.ToPrettyJson(config);
        Assert.Contains("super-secret", json, StringComparison.Ordinal);

        UploaderSettings redacted = config.FindUploader("imgur")!.ToRedacted();
        Assert.Equal("[redacted]", redacted.HeaderValue);
    }

    [Fact]
    public void HistoryAddsNewestFirstDeduplicatesAndLimits()
    {
        string path = Path.Combine(_temp, "history.json");
        var store = new HistoryStore(path);
        var first = new HistoryEntry { FilePath = Path.Combine(_temp, "a.png"), Width = 2, Height = 2 };
        var second = new HistoryEntry { FilePath = Path.Combine(_temp, "b.png"), Width = 3, Height = 3 };

        store.Add(first, 10);
        store.Add(second, 10);
        store.Add(new HistoryEntry { FilePath = first.FilePath, Width = 9, Height = 9 }, 10);

        Assert.Equal(2, store.Entries.Count);
        Assert.Equal(first.FilePath, store.Entries[0].FilePath);
        Assert.Equal(9, store.Entries[0].Width);

        for (int i = 0; i < 20; i++)
        {
            store.Add(new HistoryEntry { FilePath = Path.Combine(_temp, $"x{i}.png") }, 10);
        }

        Assert.Equal(10, store.Entries.Count);
        Assert.True(new HistoryStore(path).Entries.Count == 10);
    }

    [Fact]
    public void HistoryAttachesUploadUrl()
    {
        string path = Path.Combine(_temp, "history.json");
        var store = new HistoryStore(path);
        var entry = new HistoryEntry { FilePath = Path.Combine(_temp, "a.png") };
        store.Add(entry, 10);
        store.AttachUrl(entry.FilePath, "https://example.com/a.png", "catbox");
        Assert.Equal("https://example.com/a.png", store.Entries[0].Url);
        Assert.Equal("catbox", store.Entries[0].Provider);
    }

    [Fact]
    public void HistoryDeleteHonoursCustomCaptureRoot()
    {
        string path = Path.Combine(_temp, "history.json");
        Directory.CreateDirectory(Path.Combine(_temp, "root"));
        string inside = Path.Combine(_temp, "root", "inside.png");
        string outside = Path.Combine(_temp, "outside.png");
        File.WriteAllText(inside, "x");
        File.WriteAllText(outside, "x");

        var store = new HistoryStore(path);
        var first = new HistoryEntry { FilePath = inside };
        var second = new HistoryEntry { FilePath = outside };
        store.Add(first, 10);
        store.Add(second, 10);

        Assert.True(store.Remove(first.Id, deleteFile: true, Path.Combine(_temp, "root")));
        Assert.False(File.Exists(inside));

        Assert.True(store.Remove(second.Id, deleteFile: true, Path.Combine(_temp, "root")));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void HistoryDeleteRefusesSymlinkEscape()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string root = Path.Combine(_temp, "root");
        string outside = Path.Combine(_temp, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        string secret = Path.Combine(outside, "secret.png");
        File.WriteAllText(secret, "keep me");
        Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside);

        string path = Path.Combine(_temp, "history.json");
        var store = new HistoryStore(path);
        var entry = new HistoryEntry { FilePath = Path.Combine(root, "link", "secret.png") };
        store.Add(entry, 10);

        bool removed = store.Remove(entry.Id, deleteFile: true, root);

        Assert.True(removed);
        Assert.True(File.Exists(secret));
    }

    [Fact]
    public void TemporarySourceCleanupDeletesFilesUnderSystemTemp()
    {
        string file = Path.Combine(Path.GetTempPath(), "sharex-linux-test-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllText(file, "temp");
        CaptureLibrary.TryDeleteTemporarySource(file);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void CorruptHistoryFallsBackToEmpty()
    {
        string path = Path.Combine(_temp, "history.json");
        File.WriteAllText(path, "not json");
        Assert.Empty(new HistoryStore(path).Entries);
    }

    [Fact]
    public void AtomicWriteReplacesContentAndRestrictsPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(_temp, "atomic.json");
        File.WriteAllText(path, "old");
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        AtomicFile.WriteAllText(path, "new", UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.Equal("new", File.ReadAllText(path));
        UnixFileMode mode = File.GetUnixFileMode(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        Assert.DoesNotContain(
            Directory.GetFiles(_temp),
            f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void HistoryPruneMissingRemovesEntriesForDeletedFiles()
    {
        string path = Path.Combine(_temp, "history.json");
        string keep = Path.Combine(_temp, "keep.png");
        string gone = Path.Combine(_temp, "gone.png");
        File.WriteAllText(keep, "x");
        File.WriteAllText(gone, "x");

        var store = new HistoryStore(path);
        store.Add(new HistoryEntry { FilePath = keep }, 10);
        store.Add(new HistoryEntry { FilePath = gone }, 10);
        File.Delete(gone);

        Assert.Equal(1, store.PruneMissing());
        Assert.Single(store.Entries);
        Assert.Equal(keep, store.Entries[0].FilePath);
        Assert.Single(new HistoryStore(path).Entries);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
