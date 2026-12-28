// ShareX Linux: locate ffmpeg. GPL-3.0-or-later.
#nullable enable
using System;
using System.IO;
using System.Linq;

namespace ShareX.HelpersLib;

public static class LinuxFFmpeg
{
    /// <summary>A copy next to the application wins, then PATH. The returned file may not exist.</summary>
    public static string Find()
    {
        string bundled = FileHelpers.GetAbsolutePath("ffmpeg");
        if (File.Exists(bundled)) return bundled;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, "ffmpeg")).FirstOrDefault(File.Exists) ?? "/usr/bin/ffmpeg";
    }
}
