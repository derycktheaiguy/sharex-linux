namespace ShareX.Linux.Core;

/// <summary>Identity of the Linux port and the upstream project it derives from.</summary>
public static class AppInfo
{
    public const string ProductName = "ShareX Linux";
    public const string Version = "1.0.0";
    public const string AppId = "io.github.sharex_linux.ShareXLinux";

    /// <summary>Upstream ShareX release whose GPL-3.0 source and editor components this port uses.</summary>
    public const string UpstreamVersion = "22.5.0";
    public const string UpstreamUrl = "https://github.com/ShareX/ShareX";
    public const string License = "GPL-3.0-or-later";

    public static string VersionLine =>
        $"{ProductName} {Version} (based on ShareX {UpstreamVersion} source, GPL-3.0)";
}
