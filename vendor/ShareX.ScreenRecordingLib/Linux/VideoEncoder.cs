// ShareX Linux: H.264 encoder selection. GPL-3.0-or-later.
using System.Collections.Concurrent;
using System.Globalization;

namespace ShareX.ScreenRecordingLib;

/// <summary>
/// An encoder run by ffmpeg, or by GStreamer when GstElement is set. Static ffmpeg builds have no hardware
/// encoders, so GStreamer covers those systems.
/// </summary>
internal sealed record VideoEncoder(VideoEncoderInfo Info, string[] FfmpegInput, string FfmpegFilter, string[] FfmpegArguments, string[]? GstElement = null)
{
    private static readonly ConcurrentDictionary<string, bool> Probes = new();

    public static VideoEncoder Lossless { get; } = new(new("ShareX adaptive GIF encoder", false, false), [], "",
        ["-c:v", "libx264rgb", "-preset", "ultrafast", "-tune", "zerolatency", "-qp", "0"]);

    public static VideoEncoder Software(int bitrate, int fps) => new(new("libx264 (ffmpeg)", false, false), [], "",
        ["-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-pix_fmt", "yuv420p", .. Rate(bitrate, fps)]);

    private static string[] Rate(int bitrate, int fps) =>
        ["-b:v", Text(bitrate), "-maxrate", Text(bitrate), "-bufsize", Text(bitrate * 2L), "-g", Text(fps * 2)];

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    internal static IEnumerable<VideoEncoder> HardwareCandidates(int bitrate, int fps)
    {
        yield return new(new("h264_nvenc (ffmpeg)", true, false), [], "", ["-c:v", "h264_nvenc", "-bf", "0", "-zerolatency", "1", "-pix_fmt", "yuv420p", .. Rate(bitrate, fps)]);
        string[] nodes = Directory.Exists("/dev/dri") ? Directory.GetFiles("/dev/dri", "renderD*").Order(StringComparer.Ordinal).ToArray() : [];
        foreach (string node in nodes)
            yield return new(new($"h264_vaapi on {Path.GetFileName(node)} (ffmpeg)", true, false), ["-vaapi_device", node], ",format=nv12,hwupload",
                ["-c:v", "h264_vaapi", "-bf", "0", .. Rate(bitrate, fps)]);
        string kbps = Text(Math.Max(1, bitrate / 1000)), gop = Text(fps * 2);
        yield return new(new("nvh264enc (GStreamer)", true, false), [], "", [],
            ["nvh264enc", "bitrate=" + kbps, "gop-size=" + gop, "zerolatency=true"]);
        yield return new(new("vah264enc (GStreamer)", true, false), [], "", [],
            ["vah264enc", "bitrate=" + kbps, "key-int-max=" + gop, "b-frames=0"]);
    }

    /// <summary>Returns the first hardware encoder that really encodes a test clip of this size, or the software encoder.</summary>
    public static async Task<VideoEncoder> SelectAsync(string ffmpeg, RecordingOptions options, int width, int height,
        Action<string> diagnostic, CancellationToken cancellationToken)
    {
        if (options.IsGif) return Lossless;
        if (options.RequireHardwareEncoder)
        {
            foreach (VideoEncoder candidate in HardwareCandidates(options.VideoBitrate, options.FramesPerSecond))
            {
                string key = $"{ffmpeg}|{candidate.Info.Name}|{width}x{height}@{options.FramesPerSecond}|{options.VideoBitrate}";
                if (!Probes.TryGetValue(key, out bool works))
                    Probes[key] = works = await candidate.ProbeAsync(ffmpeg, width, height, options.FramesPerSecond, cancellationToken).ConfigureAwait(false);
                if (works) return candidate;
            }
            diagnostic("No working hardware H.264 encoder was found for this size. Using the libx264 software encoder.");
        }
        return Software(options.VideoBitrate, options.FramesPerSecond);
    }

    private async Task<bool> ProbeAsync(string ffmpeg, int width, int height, int fps, CancellationToken cancellationToken)
    {
        string? path = GstElement == null ? ffmpeg : ToolProcess.Find("gst-launch-1.0");
        if (path == null) return false;
        string[] arguments = GstElement == null
            ? ["-hide_banner", "-loglevel", "error", "-nostdin", .. FfmpegInput, "-f", "lavfi", "-i", $"color=size={width}x{height}:rate={fps}",
                "-frames:v", "5", "-vf", "format=yuv420p" + FfmpegFilter, .. FfmpegArguments, "-f", "null", "-"]
            : ["-q", "videotestsrc", "num-buffers=5", "!", $"video/x-raw,format=I420,width={width},height={height},framerate={fps}/1",
                "!", "videoconvert", "!", .. GstElement, "!", "h264parse", "!", "fakesink"];
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await ToolProcess.RunAsync(path, arguments, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (IOException) { return false; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
    }
}
