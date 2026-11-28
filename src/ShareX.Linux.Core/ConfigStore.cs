using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core;

public sealed record ConfigLoadResult(AppConfig Config, IReadOnlyList<string> Warnings);

/// <summary>Loads and saves the configuration as a private (0600) JSON document.</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _path;

    public ConfigStore(string? path = null)
    {
        _path = path ?? AppPaths.ConfigFile;
    }

    public string Path => _path;

    public ConfigLoadResult Load()
    {
        List<string> warnings = [];

        if (!File.Exists(_path))
        {
            AppConfig fresh = new();
            fresh.Normalize();
            return new ConfigLoadResult(fresh, warnings);
        }

        try
        {
            string json = File.ReadAllText(_path);
            AppConfig? config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (config is null)
            {
                throw new JsonException("Configuration document was empty.");
            }

            config.Normalize();
            return new ConfigLoadResult(config, warnings);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            warnings.Add($"Configuration could not be read; defaults were restored ({ex.GetType().Name}).");
            TryQuarantine();
            AppConfig fallback = new();
            fallback.Normalize();
            return new ConfigLoadResult(fallback, warnings);
        }
    }

    public void Save(AppConfig config)
    {
        config.Normalize();
        string json = JsonSerializer.Serialize(config, JsonOptions);
        AtomicFile.WriteAllText(_path, json, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public static string Serialize(AppConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    public static string ToPrettyJson(AppConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    private void TryQuarantine()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            string quarantine = _path + ".corrupt-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss");
            File.Move(_path, quarantine, overwrite: true);
        }
        catch (IOException)
        {
        }
    }
}
