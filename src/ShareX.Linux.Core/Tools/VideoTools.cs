using System.Diagnostics;
using System.Globalization;
using ShareX.Linux.Core.Capture;

namespace ShareX.Linux.Core.Tools;

/// <summary>Video utilities backed by a system ffmpeg: thumbnail, convert, trim, and GIF.</summary>
public static class VideoTools
{
    public static string? FfmpegPath => ExternalToolCaptureBackend.FindOnPath("ffmpeg");

    public static bool IsAvailable => FfmpegPath is not null;

    public static void ExtractThumbnail(string videoPath, string outputPath, double? atSeconds = null)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };
        if (atSeconds is { } at && at > 0)
        {
            args.AddRange(["-ss", FormatSeconds(at)]);
        }
        args.AddRange(["-i", RequireFile(videoPath), "-frames:v", "1", EnsureDirectory(outputPath)]);
        Run(args);
    }

    public static void ConvertVideo(string videoPath, string outputPath)
    {
        Run(["-y", "-hide_banner", "-loglevel", "error", "-i", RequireFile(videoPath), EnsureDirectory(outputPath)]);
    }

    public static void TrimVideo(string videoPath, string outputPath, double startSeconds, double durationSeconds)
    {
        if (startSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startSeconds), "Start time must not be negative.");
        }

        if (durationSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be positive.");
        }

        Run(["-y", "-hide_banner", "-loglevel", "error", "-ss", FormatSeconds(startSeconds),
            "-i", RequireFile(videoPath), "-t", FormatSeconds(durationSeconds), EnsureDirectory(outputPath)]);
    }

    public static void CreateGif(string videoPath, string outputPath, int fps = 10, int width = 480)
    {
        if (fps is < 1 or > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(fps), "GIF fps must be between 1 and 50.");
        }

        if (width is < 16 or > 4000)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "GIF width must be between 16 and 4000.");
        }

        Run(["-y", "-hide_banner", "-loglevel", "error", "-i", RequireFile(videoPath),
            "-vf", $"fps={fps},scale={width}:-1:flags=lanczos", "-loop", "0", EnsureDirectory(outputPath)]);
    }

    private static string RequireFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Video does not exist.", path);
        }

        return path;
    }

    private static string EnsureDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return path;
    }

    private static string FormatSeconds(double seconds) =>
        seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static void Run(IReadOnlyList<string> arguments)
    {
        string? ffmpeg = FfmpegPath ??
            throw new InvalidOperationException("ffmpeg is required for video tools. Install ffmpeg and make it available on PATH.");
        var start = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (string arg in arguments)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg failed (exit {process.ExitCode}): {error.Trim()}");
        }
    }
}
