// ShareX Linux: locates ffmpeg and reads what the video tools need to know about a file. GPL-3.0-or-later.
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ShareX.Tools;

/// <summary>Width and Height are display pixels: rotation and non-square pixels are already applied.</summary>
public sealed record LinuxVideoInfo(double Duration, int Width, int Height, double FrameRate, bool HasAudio,
    int Bitrate, string VideoCodec, string AudioCodec);

public static partial class LinuxFFmpeg
{
    /// <summary>The path from the application settings. Used when it exists; otherwise PATH is searched.</summary>
    public static string? PreferredPath { get; set; }

    public static string? Find(string? configured = null)
    {
        foreach (string? path in new[] { configured, PreferredPath })
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) &&
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(path);
        }

        IEnumerable<string> folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"))
            .Append(AppContext.BaseDirectory);
        return folders.Select(folder => Path.Combine(folder, "ffmpeg")).FirstOrDefault(File.Exists);
    }

    public static string Require(string? configured = null) => Find(configured) ?? throw new FileNotFoundException(LinuxStrings.FFmpegMissing);

    internal static Process Start(string ffmpeg, IEnumerable<string> arguments)
    {
        ProcessStartInfo info = new(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("-hide_banner");
        info.ArgumentList.Add("-nostdin");
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException(LinuxStrings.FFmpegMissing);
    }

    internal static void Kill(Process process)
    {
        try { process.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>A leading '-' or a name containing ':' must not be read as an option or a protocol.</summary>
    internal static string Input(string path) => "file:" + Path.GetFullPath(path);

    public static async Task<LinuxVideoInfo> ProbeAsync(string path, string? configured = null, CancellationToken token = default)
    {
        string ffmpeg = Require(configured);
        string log = (await RunAsync(ffmpeg, ["-i", Input(path)], token)).Error;
        double duration = ParseDuration(log);
        if (duration <= 0 && VideoStream(log) != null)
        {
            // Streamed WebM and MKV files carry no duration. Reading the packets without decoding finds it.
            string progress = (await RunAsync(ffmpeg, ["-v", "error", "-i", Input(path), "-map", "0:V:0", "-c", "copy",
                "-f", "null", "-progress", "pipe:1", "-nostats", "-"], token)).Output;
            Match last = OutTime().Matches(progress).LastOrDefault() ?? Match.Empty;
            if (last.Success) duration = long.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture) / 1000000d;
        }
        return Parse(log, duration);
    }

    private static async Task<(string Output, string Error)> RunAsync(string ffmpeg, string[] arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using Process process = Start(ffmpeg, arguments);
        using CancellationTokenRegistration registration = token.Register(() => Kill(process));
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await Task.WhenAll(output, error, process.WaitForExitAsync(CancellationToken.None)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return (await output, await error);
    }

    private static double ParseDuration(string log)
    {
        Match match = DurationLine().Match(log);
        return !match.Success ? 0 : int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 3600d +
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 60d +
            double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    private static string? VideoStream(string log) => log.Split('\n').FirstOrDefault(line =>
        line.Contains("Stream #", StringComparison.Ordinal) && line.Contains(": Video: ", StringComparison.Ordinal) &&
        !line.Contains("(attached pic)", StringComparison.Ordinal));

    internal static LinuxVideoInfo Parse(string log, double duration)
    {
        string? video = VideoStream(log);
        Match size = video == null ? Match.Empty : FrameSize().Match(video);
        if (!size.Success || !double.IsFinite(duration) || duration <= 0)
            throw new InvalidOperationException(Localization.Strings.VideoTrimmer_InvalidVideo);

        double width = int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
        double height = int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
        if (width <= 0 || height <= 0) throw new InvalidOperationException(Localization.Strings.VideoTrimmer_InvalidVideo);
        if (size.Groups[3].Success && double.Parse(size.Groups[3].Value, CultureInfo.InvariantCulture) is > 0 and double x &&
            double.Parse(size.Groups[4].Value, CultureInfo.InvariantCulture) is > 0 and double y) width = Math.Max(1, Math.Round(width * x / y));

        // Side data follows its stream, so ignore a rotation that belongs to a later one.
        string details = log[(log.IndexOf(video!, StringComparison.Ordinal) + video!.Length)..];
        int next = details.IndexOf("Stream #", StringComparison.Ordinal);
        Match rotation = Rotation().Match(next < 0 ? details : details[..next]);
        if (rotation.Success && Math.Abs(Math.Round(double.Parse(rotation.Groups[1].Value, CultureInfo.InvariantCulture)) % 180) == 90)
            (width, height) = (height, width);

        Match audio = AudioStream().Match(log), bitrate = BitrateValue().Match(log);
        return new(duration, (int)width, (int)height, ParseFrameRate(video!), audio.Success,
            bitrate.Success ? int.Parse(bitrate.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            CodecName().Match(video!).Groups[1].Value, audio.Groups[1].Value);
    }

    private static double ParseFrameRate(string stream)
    {
        static double Read(Match match) => match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        double average = Read(AverageRate().Match(stream)), rate = Read(BaseRate().Match(stream));
        // Variable frame rate recordings have a low average; their base rate keeps every frame.
        if (rate > average && rate <= 60) average = rate;
        if (average <= 0) return 30;
        foreach (int whole in new[] { 24, 30, 60 })
            if (Math.Abs(average - whole / 1.001) < 0.011) return whole / 1.001; // ffmpeg prints 23.98, 29.97 and 59.94.
        return Math.Clamp(average, 0.1, 60);
    }

    [GeneratedRegex(@"Duration: (\d+):(\d{2}):(\d{2}(?:\.\d+)?)")] private static partial Regex DurationLine();
    [GeneratedRegex(@"^out_time_us=(\d+)", RegexOptions.Multiline)] private static partial Regex OutTime();
    [GeneratedRegex(@", (\d+)x(\d+)(?: \[SAR (\d+):(\d+))?")] private static partial Regex FrameSize();
    [GeneratedRegex(@"rotation of (-?\d+(?:\.\d+)?) degrees")] private static partial Regex Rotation();
    [GeneratedRegex(@"Stream #.+?: Audio: (\w+)")] private static partial Regex AudioStream();
    [GeneratedRegex(@": Video: (\w+)")] private static partial Regex CodecName();
    [GeneratedRegex(@"bitrate: (\d+) kb/s")] private static partial Regex BitrateValue();
    [GeneratedRegex(@", (\d+(?:\.\d+)?) fps")] private static partial Regex AverageRate();
    [GeneratedRegex(@", (\d+(?:\.\d+)?) tbr")] private static partial Regex BaseRate();
}
