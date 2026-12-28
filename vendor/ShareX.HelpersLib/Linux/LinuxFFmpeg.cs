// ShareX Linux: locate ffmpeg. GPL-3.0-or-later.
#nullable enable
using System;
using System.Diagnostics;
using System.Drawing;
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

    /// <summary>First frame of a video, scaled to fit. Null for other files, which callers decode themselves.</summary>
    public static SkiaSharp.SKBitmap? GetVideoThumbnail(string filePath, Size size)
    {
        string program = Find();
        if (!FileHelpers.IsVideoFile(filePath) || !File.Exists(program)) return null;
        ProcessStartInfo info = new(program) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in new[] { "-v", "quiet", "-nostdin", "-i", Path.GetFullPath(filePath), "-frames:v", "1",
            "-vf", $"scale={size.Width}:{size.Height}:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "png", "-" })
        {
            info.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(info)!;
        using MemoryStream output = new();
        if (!process.StandardOutput.BaseStream.CopyToAsync(output).Wait(TimeSpan.FromSeconds(10)))
        {
            process.Kill(); // A damaged file or stalled network mount must not hold a thumbnail worker forever.
            return null;
        }
        return output.Length > 0 ? SkiaSharp.SKBitmap.Decode(output.ToArray()) : null;
    }
}
