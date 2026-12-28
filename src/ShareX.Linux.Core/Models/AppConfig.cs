using ShareX.Linux.Core.Uploads;

namespace ShareX.Linux.Core.Models;

public enum AfterCaptureAction
{
    Edit,
    Copy,
    Save,
    Upload,
    Pin,
    Ocr,
    Ask,
}

public enum AfterUploadAction
{
    ShortenUrl,
    CopyUrl,
    OpenUrl,
}

public enum CaptureBackend
{
    Auto,
    Portal,
    External,
}

public sealed class HotkeySettings
{
    public bool Enabled { get; set; } = true;
    public string CaptureRegion { get; set; } = "<Control><Alt>4";
    public string CaptureWindow { get; set; } = "<Control><Alt>5";
    public string CaptureFullscreen { get; set; } = "Print";
    public string OpenEditor { get; set; } = "<Control><Alt>6";
}

/// <summary>Stable identifiers stored in configuration. Do not rename these values.</summary>
public static class UrlShortenerIds
{
    public const string IsGd = "is.gd";
    public const string VGd = "v.gd";
    public const string TinyUrl = "tinyurl";
    public const string Custom = "custom";

    public static IReadOnlyList<string> All { get; } = [IsGd, VGd, TinyUrl, Custom];

    public static string Normalize(string? id)
    {
        string value = id?.Trim().ToLowerInvariant() ?? "";
        return value switch
        {
            "is.gd" or "isgd" => IsGd,
            "v.gd" or "vgd" => VGd,
            "tinyurl" or "tiny-url" or "tiny url" => TinyUrl,
            "custom" => Custom,
            _ => IsGd,
        };
    }
}

/// <summary>
/// User-configurable custom URL shortener. The URL parameter is sent as a query value
/// for GET requests and as a form/JSON value for POST requests.
/// </summary>
public sealed class CustomUrlShortenerSettings
{
    public string Endpoint { get; set; } = "";
    public string Method { get; set; } = "POST";
    public string UrlParameterName { get; set; } = "url";
    public string BodyMode { get; set; } = "form"; // form | json | query | none
    public string ResponseMode { get; set; } = "text"; // text | json
    public string ResponsePath { get; set; } = "";
    public string ResultUrlFormat { get; set; } = "$result";
    public string HeaderName { get; set; } = "";
    public string HeaderValue { get; set; } = "";

    public CustomUrlShortenerSettings Clone() => new()
    {
        Endpoint = Endpoint,
        Method = Method,
        UrlParameterName = UrlParameterName,
        BodyMode = BodyMode,
        ResponseMode = ResponseMode,
        ResponsePath = ResponsePath,
        ResultUrlFormat = ResultUrlFormat,
        HeaderName = HeaderName,
        HeaderValue = HeaderValue,
    };

    public CustomUrlShortenerSettings ToRedacted()
    {
        CustomUrlShortenerSettings copy = Clone();
        copy.Endpoint = string.IsNullOrWhiteSpace(copy.Endpoint) ? "" : "[redacted]";
        copy.HeaderValue = string.IsNullOrEmpty(copy.HeaderValue) ? "" : "[redacted]";
        return copy;
    }

    public void Normalize()
    {
        Endpoint ??= "";
        Method = string.Equals(Method, "GET", StringComparison.OrdinalIgnoreCase) ? "GET" : "POST";
        UrlParameterName = string.IsNullOrWhiteSpace(UrlParameterName) ? "url" : UrlParameterName.Trim();
        BodyMode = BodyMode?.Trim().ToLowerInvariant() switch
        {
            "json" => "json",
            "query" => "query",
            "none" => "none",
            _ => "form",
        };
        ResponseMode = string.Equals(ResponseMode, "json", StringComparison.OrdinalIgnoreCase) ? "json" : "text";
        ResponsePath ??= "";
        ResultUrlFormat = string.IsNullOrWhiteSpace(ResultUrlFormat) ? "$result" : ResultUrlFormat;
        HeaderName ??= "";
        HeaderValue ??= "";
    }

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(Endpoint) || !UrlPolicy.IsAllowed(Endpoint))
        {
            errors.Add("Custom shortener endpoint must be HTTPS (loopback HTTP is allowed).");
        }

        if (Method.ToUpperInvariant() is not ("GET" or "POST"))
        {
            errors.Add("Custom shortener method must be GET or POST.");
        }

        if (BodyMode.ToLowerInvariant() is not ("form" or "json" or "query" or "none"))
        {
            errors.Add("Custom shortener body mode must be form, json, query or none.");
        }

        if (UrlParameterName.Length is 0 or > 128 || UrlParameterName.Any(char.IsControl))
        {
            errors.Add("Custom shortener URL parameter name is invalid.");
        }

        if (ResponseMode is not ("text" or "json"))
        {
            errors.Add("Custom shortener response mode must be text or json.");
        }
        else if (ResponseMode == "json" && string.IsNullOrWhiteSpace(ResponsePath))
        {
            errors.Add("A JSON response path is required for a custom shortener.");
        }

        if (ContainsNewline(ResultUrlFormat))
        {
            errors.Add("Custom shortener result format must not contain line breaks.");
        }

        if (HeaderName.Length > 0 && !IsValidHeaderName(HeaderName))
        {
            errors.Add("Custom shortener header name is not a valid HTTP token or is restricted.");
        }

        if (ContainsNewline(HeaderValue))
        {
            errors.Add("Custom shortener header value must not contain line breaks.");
        }

        return errors;
    }

    private static bool ContainsNewline(string? value) =>
        value is not null && (value.Contains('\r') || value.Contains('\n'));

    private static bool IsValidHeaderName(string name)
    {
        if (name.Length is 0 or > 128)
        {
            return false;
        }

        foreach (char c in name)
        {
            bool token = c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' ||
                         c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or
                             '^' or '_' or '`' or '|' or '~';
            if (!token)
            {
                return false;
            }
        }

        return !name.Equals("Host", StringComparison.OrdinalIgnoreCase) &&
               !name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
               !name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
               !name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
               !name.Equals("Connection", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class UrlShortenerSettings
{
    public string Id { get; set; } = UrlShortenerIds.IsGd;
    public CustomUrlShortenerSettings Custom { get; set; } = new();
    public string ClipboardFormat { get; set; } = "$result";
    public string OpenUrlFormat { get; set; } = "$result";
    public int TimeoutSeconds { get; set; } = 15;

    public UrlShortenerSettings Clone() => new()
    {
        Id = Id,
        Custom = Custom.Clone(),
        ClipboardFormat = ClipboardFormat,
        OpenUrlFormat = OpenUrlFormat,
        TimeoutSeconds = TimeoutSeconds,
    };

    public UrlShortenerSettings ToRedacted()
    {
        UrlShortenerSettings copy = Clone();
        copy.Custom = Custom.ToRedacted();
        return copy;
    }

    public void Normalize()
    {
        Id = UrlShortenerIds.Normalize(Id);
        Custom ??= new CustomUrlShortenerSettings();
        Custom.Normalize();
        ClipboardFormat = string.IsNullOrWhiteSpace(ClipboardFormat) ? "$result" : ClipboardFormat;
        OpenUrlFormat = string.IsNullOrWhiteSpace(OpenUrlFormat) ? "$result" : OpenUrlFormat;
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 1, 60);
    }

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (TimeoutSeconds is < 1 or > 60)
        {
            errors.Add("URL shortener timeout must be between 1 and 60 seconds.");
        }

        if (UrlShortenerIds.Normalize(Id) == UrlShortenerIds.Custom)
        {
            errors.AddRange(Custom.Validate());
        }

        return errors;
    }
}

public sealed class UploaderSettings
{
    public required string Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public string Endpoint { get; set; } = "";
    public string FieldName { get; set; } = "file";
    public string HeaderName { get; set; } = "";
    public string HeaderValue { get; set; } = "";
    public string ResponseMode { get; set; } = "text"; // text | json
    public string ResponsePath { get; set; } = "";
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
    public int MaxFileSizeMb { get; set; } = 100;

    public UploaderSettings Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        Endpoint = Endpoint,
        FieldName = FieldName,
        HeaderName = HeaderName,
        HeaderValue = HeaderValue,
        ResponseMode = ResponseMode,
        ResponsePath = ResponsePath,
        Fields = new Dictionary<string, string>(Fields, StringComparer.Ordinal),
        MaxFileSizeMb = MaxFileSizeMb,
    };

    public UploaderSettings ToRedacted()
    {
        UploaderSettings copy = Clone();
        copy.HeaderValue = string.IsNullOrEmpty(copy.HeaderValue) ? "" : "[redacted]";
        return copy;
    }
}

public sealed class RegionRect
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public bool IsValid => Width > 0 && Height > 0;

    public RegionRect Clone() => new() { X = X, Y = Y, Width = Width, Height = Height };

    public void Normalize()
    {
        if (Width <= 0 || Height <= 0 || X < 0 || Y < 0)
        {
            X = 0;
            Y = 0;
            Width = 0;
            Height = 0;
        }
    }
}

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public string CaptureDirectory { get; set; } = "";
    public string FilenamePattern { get; set; } = "%y-%mo-%d_%h-%mi-%s";
    public string SubfolderPattern { get; set; } = "%y-%mo";
    public RegionRect? CustomRegion { get; set; }
    public RegionRect? LastRegion { get; set; }
    public AfterCaptureAction AfterCapture { get; set; } = AfterCaptureAction.Edit;
    /// <summary>Ordered after-capture steps (ShareX-style task chain). When non-empty this
    /// replaces the single <see cref="AfterCapture"/> action. Ask prompts once for one action.</summary>
    public List<AfterCaptureAction> AfterCaptureChain { get; set; } = [];
    public List<AfterUploadAction> AfterUploadChain { get; set; } = [AfterUploadAction.CopyUrl];
    public UrlShortenerSettings Shortener { get; set; } = new();
    public bool CopyToClipboard { get; set; } = false;
    public bool AutoSave { get; set; } = true;
    public string ActiveUploaderId { get; set; } = "catbox";
    public int HistoryLimit { get; set; } = 500;
    public CaptureBackend CaptureBackend { get; set; } = CaptureBackend.Auto;
    public bool EnableGlobalShortcuts { get; set; } = true;
    public bool ConfirmOnDelete { get; set; } = true;
    public bool RecordAsGif { get; set; } = false;
    public int AutoCaptureIntervalSeconds { get; set; } = 10;
    public HotkeySettings Hotkeys { get; set; } = new();
    public List<UploaderSettings> Uploaders { get; set; } = CreateDefaultUploaders();

    public static List<UploaderSettings> CreateDefaultUploaders() =>
    [
        new UploaderSettings
        {
            Id = "catbox",
            Name = "catbox.moe",
            Enabled = true,
            Endpoint = "https://catbox.moe/user/api.php",
            FieldName = "fileToUpload",
            ResponseMode = "text",
            MaxFileSizeMb = 200,
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["reqtype"] = "fileupload" },
        },
        new UploaderSettings
        {
            Id = "0x0",
            Name = "0x0.st",
            Enabled = true,
            Endpoint = "https://0x0.st",
            FieldName = "file",
            ResponseMode = "text",
            MaxFileSizeMb = 512,
        },
        new UploaderSettings
        {
            Id = "imgur",
            Name = "Imgur (client ID required)",
            Enabled = false,
            Endpoint = "https://api.imgur.com/3/image",
            FieldName = "image",
            HeaderName = "Authorization",
            HeaderValue = "Client-ID ",
            ResponseMode = "json",
            ResponsePath = "data.link",
            MaxFileSizeMb = 20,
        },
        new UploaderSettings
        {
            Id = "custom",
            Name = "Custom HTTP endpoint",
            Enabled = false,
            Endpoint = "",
            FieldName = "file",
            ResponseMode = "text",
            MaxFileSizeMb = 100,
        },
    ];

    public string ResolveCaptureDirectory() =>
        string.IsNullOrWhiteSpace(CaptureDirectory) ? AppPaths.CaptureDir : CaptureDirectory;

    public UploaderSettings? FindUploader(string? id) =>
        Uploaders.FirstOrDefault(u => string.Equals(u.Id, id, StringComparison.Ordinal));

    /// <summary>Repairs values that can be produced by an older config or a hand edit.</summary>
    public void Normalize()
    {
        SchemaVersion = 1;
        HistoryLimit = Math.Clamp(HistoryLimit, 10, 5000);
        AutoCaptureIntervalSeconds = Math.Clamp(AutoCaptureIntervalSeconds, 1, 3600);
        FilenamePattern = string.IsNullOrWhiteSpace(FilenamePattern) ? "%y-%mo-%d_%h-%mi-%s" : FilenamePattern;
        SubfolderPattern ??= "";
        CaptureDirectory ??= "";
        CustomRegion?.Normalize();
        if (CustomRegion is { IsValid: false })
        {
            CustomRegion = null;
        }
        LastRegion?.Normalize();
        if (LastRegion is { IsValid: false })
        {
            LastRegion = null;
        }
        Hotkeys ??= new HotkeySettings();
        // Preserve order while dropping duplicates; a task chain is a set of steps, not a multiset.
        AfterCaptureChain = (AfterCaptureChain ?? [])
            .Where(a => Enum.IsDefined(a))
            .Distinct()
            .ToList();
        List<AfterUploadAction> afterUploadChain = (AfterUploadChain ?? [AfterUploadAction.CopyUrl])
            .Where(a => Enum.IsDefined(a))
            .Distinct()
            .ToList();
        if (AfterUploadChain is { Count: > 0 } && afterUploadChain.Count == 0)
        {
            afterUploadChain.Add(AfterUploadAction.CopyUrl);
        }

        AfterUploadChain = afterUploadChain;
        Shortener ??= new UrlShortenerSettings();
        Shortener.Normalize();
        EnabledUploadersEnsureDefaults();

        foreach (UploaderSettings uploader in Uploaders)
        {
            uploader.Name ??= "";
            uploader.Endpoint ??= "";
            uploader.FieldName = string.IsNullOrWhiteSpace(uploader.FieldName) ? "file" : uploader.FieldName;
            uploader.HeaderName ??= "";
            uploader.HeaderValue ??= "";
            uploader.ResponseMode = string.Equals(uploader.ResponseMode, "json", StringComparison.OrdinalIgnoreCase)
                ? "json"
                : "text";
            uploader.ResponsePath ??= "";
            uploader.Fields ??= new Dictionary<string, string>(StringComparer.Ordinal);
            uploader.MaxFileSizeMb = Math.Clamp(uploader.MaxFileSizeMb, 1, 2048);
        }

        if (FindUploader(ActiveUploaderId) is null)
        {
            ActiveUploaderId = Uploaders.FirstOrDefault(u => u.Enabled)?.Id ?? "catbox";
        }
    }

    private void EnabledUploadersEnsureDefaults()
    {
        Uploaders ??= [];
        foreach (UploaderSettings template in CreateDefaultUploaders())
        {
            if (FindUploader(template.Id) is null)
            {
                Uploaders.Add(template);
            }
        }
    }

    public AppConfig Clone()
    {
        AppConfig copy = (AppConfig)MemberwiseClone();
        copy.Hotkeys = new HotkeySettings
        {
            Enabled = Hotkeys.Enabled,
            CaptureRegion = Hotkeys.CaptureRegion,
            CaptureWindow = Hotkeys.CaptureWindow,
            CaptureFullscreen = Hotkeys.CaptureFullscreen,
            OpenEditor = Hotkeys.OpenEditor,
        };
        copy.Uploaders = Uploaders.Select(u => u.Clone()).ToList();
        copy.AfterCaptureChain = new List<AfterCaptureAction>(AfterCaptureChain);
        copy.AfterUploadChain = new List<AfterUploadAction>(AfterUploadChain);
        copy.Shortener = Shortener.Clone();
        copy.CustomRegion = CustomRegion?.Clone();
        copy.LastRegion = LastRegion?.Clone();
        return copy;
    }

    /// <summary>Safe representation for diagnostics and logs.</summary>
    public object ToRedacted() => new
    {
        SchemaVersion,
        CaptureDirectory,
        FilenamePattern,
        SubfolderPattern,
        CustomRegion = CustomRegion is null ? null : new { CustomRegion.X, CustomRegion.Y, CustomRegion.Width, CustomRegion.Height },
        LastRegion = LastRegion is null ? null : new { LastRegion.X, LastRegion.Y, LastRegion.Width, LastRegion.Height },
        AfterCapture = AfterCapture.ToString(),
        AfterCaptureChain = AfterCaptureChain.Select(a => a.ToString()).ToArray(),
        AfterUploadChain = AfterUploadChain.Select(a => a.ToString()).ToArray(),
        Shortener = Shortener.ToRedacted(),
        CopyToClipboard,
        AutoSave,
        ActiveUploaderId,
        HistoryLimit,
        CaptureBackend = CaptureBackend.ToString(),
        EnableGlobalShortcuts,
        ConfirmOnDelete,
        RecordAsGif,
        AutoCaptureIntervalSeconds,
        Hotkeys,
        Uploaders = Uploaders.Select(u => u.ToRedacted()),
    };
}
