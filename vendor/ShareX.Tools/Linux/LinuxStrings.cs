// ShareX Linux: messages that have no upstream translation. GPL-3.0-or-later.
using ShareX.HelpersLib;

namespace ShareX.Tools;

public static class LinuxStrings
{
    public const string FFmpegMissing = "FFmpeg was not found. Install the ffmpeg package or select its path in the screen recording settings.";
    public const string HighlighterOnWayland = "Mouse highlighting is not available in a Wayland session, because Wayland does not tell " +
        "applications where the pointer is or when it is clicked. Log in with an X11 session to use it.";
    public const string WaylandWindows = "This is a Wayland session. Only applications running through XWayland can be listed or changed here; " +
        "native Wayland windows are hidden from other applications.";
    public const string NoTarget = "No X11 window was found at that position.";

    // Upstream's text blames Windows media components.
    public static string PlaybackError => OperatingSystem.IsWindows()
        ? Localization.Strings.VideoTrimmer_PlaybackError : "ShareX could not play this video. {0}";

    // Avalonia's GTK dialogs later put a fake path in WAYLAND_DISPLAY, also in X11 sessions.
    public static bool ShowWaylandNotice { get; } = !OperatingSystem.IsWindows() && X11.IsWaylandSession &&
        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")?.StartsWith("/proc/fake-display", StringComparison.Ordinal) != true;
}
