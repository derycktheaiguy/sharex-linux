namespace ShareX.Linux.Core.Models;

public enum AfterCaptureAction
{
    Edit,
    Copy,
    Save,
    Upload,
    Pin,
    Ocr,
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

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public string CaptureDirectory { get; set; } = "";
    public string FilenamePattern { get; set; } = "%y-%mo-%d_%h-%mi-%s";
    public string SubfolderPattern { get; set; } = "%y-%mo";
    public AfterCaptureAction AfterCapture { get; set; } = AfterCaptureAction.Edit;
    public bool CopyToClipboard { get; set; } = false;
    public bool AutoSave { get; set; } = true;
    public string ActiveUploaderId { get; set; } = "catbox";
    public int HistoryLimit { get; set; } = 500;
    public CaptureBackend CaptureBackend { get; set; } = CaptureBackend.Auto;
    public bool EnableGlobalShortcuts { get; set; } = true;
    public bool ConfirmOnDelete { get; set; } = true;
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
        FilenamePattern = string.IsNullOrWhiteSpace(FilenamePattern) ? "%y-%mo-%d_%h-%mi-%s" : FilenamePattern;
        SubfolderPattern ??= "";
        CaptureDirectory ??= "";
        Hotkeys ??= new HotkeySettings();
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
        return copy;
    }

    /// <summary>Safe representation for diagnostics and logs.</summary>
    public object ToRedacted() => new
    {
        SchemaVersion,
        CaptureDirectory,
        FilenamePattern,
        SubfolderPattern,
        AfterCapture = AfterCapture.ToString(),
        CopyToClipboard,
        AutoSave,
        ActiveUploaderId,
        HistoryLimit,
        CaptureBackend = CaptureBackend.ToString(),
        EnableGlobalShortcuts,
        ConfirmOnDelete,
        Hotkeys,
        Uploaders = Uploaders.Select(u => u.ToRedacted()),
    };
}
