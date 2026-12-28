using System.Text.Json;
using System.Text.Json.Serialization;
using ShareX.Linux.Core.Capture;

namespace ShareX.Linux.Core;

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = "";
    public string? Url { get; set; }
    public string? Provider { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShortenedUrl { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingFormat? RecordingFormat { get; set; }

    [JsonIgnore]
    public bool IsRecording => RecordingFormat is not null ||
        string.Equals(System.IO.Path.GetExtension(FilePath), ".mp4", StringComparison.OrdinalIgnoreCase);
}

public sealed class HistoryDocument
{
    public int SchemaVersion { get; set; } = 1;
    public List<HistoryEntry> Entries { get; set; } = [];
}

/// <summary>Small, atomic, append-oriented history of captures and their upload URLs.</summary>
public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _path;
    private readonly object _gate = new();
    private HistoryDocument _document = new();

    public HistoryStore(string? path = null)
    {
        _path = path ?? AppPaths.HistoryFile;
        _document = LoadFromDisk();
    }

    public string Path => _path;

    public IReadOnlyList<HistoryEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _document.Entries.ToList();
            }
        }
    }

    public HistoryEntry Add(HistoryEntry entry, int limit)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            var updated = new HistoryDocument
            {
                SchemaVersion = _document.SchemaVersion,
                Entries = [entry, .. _document.Entries
                    .Where(e => !string.Equals(e.FilePath, entry.FilePath, StringComparison.Ordinal))
                    .Take(Math.Clamp(limit, 10, 5000) - 1)],
            };
            SaveLocked(updated);
            _document = updated;
            return entry;
        }
    }

    public void AttachUrl(string filePath, string url, string provider, string? shortenedUrl = null)
    {
        lock (_gate)
        {
            HistoryEntry? entry = _document.Entries.FirstOrDefault(e =>
                string.Equals(e.FilePath, filePath, StringComparison.Ordinal));
            if (entry is null)
            {
                return;
            }

            entry.Url = url;
            entry.Provider = provider;
            entry.ShortenedUrl = string.IsNullOrWhiteSpace(shortenedUrl) ? null : shortenedUrl;
            SaveLocked();
        }
    }

    public bool Remove(string id, bool deleteFile, string? captureRoot = null)
    {
        lock (_gate)
        {
            HistoryEntry? entry = _document.Entries.FirstOrDefault(e => e.Id == id);
            if (entry is null)
            {
                return false;
            }

            _document.Entries.Remove(entry);
            SaveLocked();

            if (deleteFile && File.Exists(entry.FilePath) && IsInside(entry.FilePath, captureRoot))
            {
                File.Delete(entry.FilePath);
            }

            return true;
        }
    }

    public void Clear(bool deleteFiles, string? captureRoot = null)
    {
        lock (_gate)
        {
            if (deleteFiles)
            {
                foreach (HistoryEntry entry in _document.Entries)
                {
                    if (File.Exists(entry.FilePath) && IsInside(entry.FilePath, captureRoot))
                    {
                        File.Delete(entry.FilePath);
                    }
                }
            }

            _document.Entries.Clear();
            SaveLocked();
        }
    }

    /// <summary>Drops entries whose files were deleted outside the app. Returns the removed count.</summary>
    public int PruneMissing()
    {
        lock (_gate)
        {
            int removed = _document.Entries.RemoveAll(e => !File.Exists(e.FilePath));
            if (removed > 0)
            {
                SaveLocked();
            }

            return removed;
        }
    }

    private static bool IsInside(string path, string? captureRoot)
    {
        string root = RealPath(System.IO.Path.GetFullPath(captureRoot ?? AppPaths.CaptureDir));
        string candidate = RealPath(path);
        string rootWithSeparator = root.EndsWith(System.IO.Path.DirectorySeparatorChar)
            ? root
            : root + System.IO.Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootWithSeparator, StringComparison.Ordinal);
    }

    /// <summary>Resolves symlinks in every path component so containment checks cannot be bypassed.</summary>
    private static string RealPath(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        string? root = System.IO.Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return full;
        }

        string current = root;
        foreach (string part in full[root.Length..].Split(
                     System.IO.Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = System.IO.Path.Combine(current, part);
            try
            {
                FileSystemInfo info = Directory.Exists(current)
                    ? new DirectoryInfo(current)
                    : new FileInfo(current);
                FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    current = target.FullName;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return current;
    }

    private HistoryDocument LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new HistoryDocument();
            }

            string json = File.ReadAllText(_path);
            HistoryDocument? document = JsonSerializer.Deserialize<HistoryDocument>(json, JsonOptions);
            if (document is null)
            {
                return new HistoryDocument();
            }

            document.Entries ??= [];
            foreach (HistoryEntry entry in document.Entries)
            {
                entry.FilePath ??= "";
                if (string.IsNullOrWhiteSpace(entry.Id))
                {
                    entry.Id = Guid.NewGuid().ToString("N");
                }
            }

            return document;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new HistoryDocument();
        }
    }

    private void SaveLocked(HistoryDocument? document = null)
    {
        string json = JsonSerializer.Serialize(document ?? _document, JsonOptions);
        AtomicFile.WriteAllText(_path, json, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
