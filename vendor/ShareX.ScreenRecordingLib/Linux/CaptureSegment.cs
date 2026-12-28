// ShareX Linux: one uninterrupted stretch of capture. GPL-3.0-or-later.
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ShareX.ScreenRecordingLib;

/// <summary>Everything a segment needs that stays fixed for the whole recording.</summary>
internal sealed record CaptureSettings(RecordingOptions Options, string Ffmpeg, string? GstLaunch, string? Display, string Stage, int Width, int Height)
{
    public VideoEncoder Encoder { get; set; } = VideoEncoder.Lossless;
    /// <summary>Null disables the overlay. An empty format lets the driver choose.</summary>
    public (string Device, string InputFormat)? Camera { get; set; }
}

internal sealed record SegmentFile(string Video, string? Audio, long Frames, long Dropped);

/// <summary>
/// ffmpeg writes video to a Matroska file and audio to a WAV file. Pausing ends a segment and resuming starts the
/// next one. On Wayland GStreamer reads PipeWire and passes raw frames to ffmpeg through a named pipe.
/// </summary>
internal sealed class CaptureSegment : IAsyncDisposable
{
    private const string AudioCaps = "audio/x-raw,format=S16LE,rate=48000,channels=2,layout=interleaved";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);
    /// <summary>These inputs describe themselves. Probing would delay the start by half a second.</summary>
    private static readonly string[] NoProbing = ["-probesize", "32", "-analyzeduration", "0"];
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string video;
    private readonly string? audio;
    private readonly int fps;
    private ToolProcess? ffmpeg, source, encoder;
    private long frames, dropped;

    private CaptureSegment(CaptureSettings settings, int index)
    {
        video = Path.Combine(settings.Stage, $"video{index}.mkv");
        audio = settings.Options.HasAudio ? Path.Combine(settings.Stage, $"audio{index}.wav") : null;
        fps = settings.Options.FramesPerSecond;
    }

    /// <summary>Completes when capture ends by itself: duration reached, window closed or sharing stopped.</summary>
    public Task Exited => ffmpeg!.Exited;
    public string Errors => string.Join(" ", new[] { ffmpeg, source, encoder }.Where(tool => tool?.Errors.Length > 0).Select(tool => $"{tool!.Name}: {tool.Errors}"));
    /// <summary>The audio source stopped while video continues.</summary>
    public bool AudioLost => audio != null && source is { Exited.IsCompleted: true } && !Exited.IsCompleted;
    /// <summary>When the first frame was captured, on the RecordingClock timeline.</summary>
    public long StartTimestamp { get; private set; }

    public static async Task<CaptureSegment> StartAsync(CaptureSettings settings, int index, X11Target? x11, Rectangle region,
        PortalScreenCast? portal, TimeSpan duration, CancellationToken cancellationToken)
    {
        CaptureSegment segment = new(settings, index);
        try
        {
            await segment.LaunchAsync(settings, index, x11, region, portal, duration, cancellationToken).ConfigureAwait(false);
            return segment;
        }
        catch
        {
            await segment.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task LaunchAsync(CaptureSettings settings, int index, X11Target? x11, Rectangle region, PortalScreenCast? portal,
        TimeSpan duration, CancellationToken cancellationToken)
    {
        string? sourceFifo = null, encoderFifo = null;
        if (settings.Encoder.GstElement != null)
        {
            encoderFifo = ToolProcess.CreateFifo(Path.Combine(settings.Stage, $"frames{index}.fifo"));
            encoder = await ToolProcess.StartAsync(settings.GstLaunch!, EncoderArguments(settings.Encoder, encoderFifo, video)).ConfigureAwait(false);
        }
        if (portal != null)
        {
            sourceFifo = ToolProcess.CreateFifo(Path.Combine(settings.Stage, $"source{index}.fifo"));
            using SafeHandle remote = await portal.OpenRemoteAsync().ConfigureAwait(false);
            source = await ToolProcess.StartAsync(settings.GstLaunch!, PortalArguments(settings.Options, portal.Streams, region,
                settings.Width, settings.Height, (int)remote.DangerousGetHandle(), sourceFifo), null, remote).ConfigureAwait(false);
        }
        else if (audio != null)
        {
            sourceFifo = ToolProcess.CreateFifo(Path.Combine(settings.Stage, $"source{index}.fifo"));
            source = await ToolProcess.StartAsync(settings.GstLaunch!,
                ["-q", .. AudioElements(settings.Options), "!", "filesink", "location=" + sourceFifo, "buffer-mode=unbuffered", "sync=false"]).ConfigureAwait(false);
        }
        ffmpeg = await ToolProcess.StartAsync(settings.Ffmpeg,
            FfmpegArguments(settings, x11, sourceFifo, encoderFifo ?? video, audio, duration), OnProgress).ConfigureAwait(false);

        List<Task> waits = [firstFrame.Task, ffmpeg.Exited];
        if (source != null) waits.Add(source.Exited);
        if (encoder != null) waits.Add(encoder.Exited);
        Task first;
        try { first = await Task.WhenAny(waits).WaitAsync(StartTimeout, cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { throw new TimeoutException("Screen capture did not deliver a frame in time. " + Errors); }
        if (firstFrame.Task.IsCompleted) return;
        // A very short fixed duration can finish before its first progress report is read.
        ToolProcess stopped = first == ffmpeg.Exited ? ffmpeg : first == source?.Exited ? source! : encoder!;
        await stopped.DrainAsync().ConfigureAwait(false);
        if (firstFrame.Task.IsCompleted) return;
        throw new IOException($"{(stopped == source && portal == null ? "Audio" : "Screen")} capture could not start. {Errors}");
    }

    private void OnProgress(string line)
    {
        int separator = line.IndexOf('=');
        if (separator < 0 || !long.TryParse(line.AsSpan(separator + 1), CultureInfo.InvariantCulture, out long value)) return;
        if (line.StartsWith("frame=", StringComparison.Ordinal) && value > 0)
        {
            Volatile.Write(ref frames, value);
            if (!firstFrame.Task.IsCompleted)
            {
                StartTimestamp = RecordingClock.Now - (value - 1) * TimeSpan.TicksPerSecond / fps;
                firstFrame.TrySetResult();
            }
        }
        else if (line.StartsWith("drop_frames=", StringComparison.Ordinal)) Volatile.Write(ref dropped, value);
    }

    /// <summary>Ends the segment and returns its files, or null when nothing usable was written.</summary>
    /// <param name="end">When the user stopped or paused, on the RecordingClock timeline. Later frames are cut. Zero keeps all.</param>
    public async Task<SegmentFile?> FinishAsync(long end, CancellationToken cancellationToken)
    {
        if (!ffmpeg!.Exited.IsCompleted) ffmpeg.Quit();
        try
        {
            await ffmpeg.Exited.WaitAsync(StopTimeout, cancellationToken).ConfigureAwait(false);
            if (encoder != null) await encoder.Exited.WaitAsync(StopTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) { throw new TimeoutException("The recording could not be finalized in time. " + Errors); }
        await ffmpeg.DrainAsync().ConfigureAwait(false);
        source?.Kill();
        long count = Volatile.Read(ref frames);
        // ffmpeg takes a moment to react to the stop request and keeps capturing meanwhile.
        if (end > 0) count = Math.Min(count, Math.Max(1, (long)Math.Round((end - StartTimestamp) * (double)fps / TimeSpan.TicksPerSecond)));
        if (count == 0 || !File.Exists(video) || new FileInfo(video).Length == 0) return null;
        return new(video, audio != null && File.Exists(audio) ? audio : null, count, Volatile.Read(ref dropped));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (ToolProcess? tool in new[] { ffmpeg, source, encoder }) tool?.Kill();
        foreach (ToolProcess? tool in new[] { ffmpeg, source, encoder })
            if (tool != null) await tool.DisposeAsync().ConfigureAwait(false);
    }

    internal static List<string> FfmpegArguments(CaptureSettings settings, X11Target? x11, string? source, string videoOutput,
        string? audioOutput, TimeSpan duration)
    {
        RecordingOptions options = settings.Options;
        string fps = options.FramesPerSecond.ToString(CultureInfo.InvariantCulture);
        List<string> arguments = ["-hide_banner", "-loglevel", "error", "-nostats", "-stats_period", "0.1", "-progress", "pipe:1", "-y",
            .. settings.Encoder.FfmpegInput];
        int inputs = 1;
        string audioInput = "0:a:0";
        if (x11 != null)
        {
            arguments.AddRange([.. NoProbing, "-f", "x11grab", "-thread_queue_size", "8", "-framerate", fps, "-draw_mouse", options.IncludeCursor ? "1" : "0",
                "-video_size", $"{settings.Width}x{settings.Height}", "-grab_x", Number(x11.Area.X), "-grab_y", Number(x11.Area.Y)]);
            if (x11.Window != 0) arguments.AddRange(["-window_id", Number(x11.Window)]);
            arguments.AddRange(["-i", settings.Display!]);
            if (audioOutput != null)
            {
                // Both inputs carry wall clock timestamps, so isync keeps their real offset.
                arguments.AddRange([.. NoProbing, "-f", "s16le", "-ar", "48000", "-ac", "2", "-thread_queue_size", "1024",
                    "-use_wallclock_as_timestamps", "1", "-isync", "0", "-i", source!]);
                audioInput = $"{inputs++}:a:0";
            }
        }
        else arguments.AddRange([.. NoProbing, "-f", "matroska", "-thread_queue_size", "16", "-i", source!]);

        string pixels = options.IsGif ? "format=bgr0" : "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p";
        string graph = "[0:v]" + pixels;
        if (settings.Camera is (string device, string inputFormat))
        {
            CameraCaptureInfo info = GetCameraInfo(options, device, inputFormat);
            arguments.AddRange(["-f", "v4l2", "-thread_queue_size", "8"]);
            if (inputFormat.Length > 0) arguments.AddRange(["-input_format", inputFormat]);
            arguments.AddRange(["-framerate", Number(options.CameraFramesPerSecond), "-video_size", $"{info.Width}x{info.Height}", "-i", device]);
            int cameraInput = inputs++;
            Rectangle bounds = GetCameraBounds(options, info, settings.Width, settings.Height);
            string? mask = null;
            if (options.CameraShape == CameraOverlayShape.Circle)
            {
                mask = Path.Combine(settings.Stage, "circle.pgm");
                WriteCircleMask(mask, bounds.Width);
                arguments.AddRange(["-i", mask]);
            }
            graph = CameraGraph(options, pixels, bounds, cameraInput, mask == null ? null : inputs++);
        }
        arguments.AddRange(["-filter_complex", graph + settings.Encoder.FfmpegFilter + "[v]", "-map", "[v]", "-fps_mode", "cfr", "-r", fps]);
        if (duration > TimeSpan.Zero) arguments.AddRange(["-t", Seconds(duration)]);
        // Raw frames go to the GStreamer encoder as Y4M, which needs no seeking or index.
        if (settings.Encoder.GstElement != null) arguments.AddRange(["-pix_fmt", "yuv420p", "-f", "yuv4mpegpipe", videoOutput]);
        else arguments.AddRange([.. settings.Encoder.FfmpegArguments, "-f", "matroska", videoOutput]);
        if (audioOutput != null)
        {
            arguments.AddRange(["-map", audioInput, "-af", "aresample=async=1000:first_pts=0", "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2"]);
            if (duration > TimeSpan.Zero) arguments.AddRange(["-t", Seconds(duration)]);
            arguments.AddRange(["-f", "wav", audioOutput]);
        }
        return arguments;
    }

    internal static string CameraGraph(RecordingOptions options, string pixels, Rectangle bounds, int camera, int? mask)
    {
        string size = $"{bounds.Width}:{bounds.Height}";
        // The driver can deliver another aspect ratio, so fit inside the tile and place by the real size.
        string x = options.CameraPosition is CameraOverlayPosition.TopRight or CameraOverlayPosition.BottomRight ? $"W-w-{Number(bounds.X)}" : Number(bounds.X);
        string y = options.CameraPosition is CameraOverlayPosition.BottomLeft or CameraOverlayPosition.BottomRight ? $"H-h-{Number(bounds.Y)}" : Number(bounds.Y);
        string tile = mask is int index
            ? $"[{camera}:v]crop='min(iw,ih)':'min(iw,ih)',scale={size},format=yuva444p[c];[{index}:v]format=gray[m];[c][m]alphamerge[tile]"
            : $"[{camera}:v]scale={size}:force_original_aspect_ratio=decrease:out_color_matrix=bt709:out_range=tv[tile]";
        // eof_action=pass removes the tile if the camera is unplugged. Screen recording continues.
        return $"[0:v]{pixels}[base];{tile};[base][tile]overlay=x={x}:y={y}:eof_action=pass:format={(options.IsGif ? "gbrp" : "yuv420")}," +
            (options.IsGif ? "format=bgr0" : "format=yuv420p");
    }

    internal static CameraCaptureInfo GetCameraInfo(RecordingOptions options, string name, string inputFormat)
    {
        (int width, int height) = options.CameraResolution switch
        {
            CameraCaptureResolution.Size640x480 => (640, 480),
            CameraCaptureResolution.Size1920x1080 => (1920, 1080),
            _ => (1280, 720)
        };
        return new(name, width, height, options.CameraFramesPerSecond, inputFormat.Length > 0 ? inputFormat : "automatic");
    }

    /// <summary>Tile size, with X and Y as distances from the chosen corner. Same sizing as the Windows overlay.</summary>
    internal static Rectangle GetCameraBounds(RecordingOptions options, CameraCaptureInfo info, int width, int height)
    {
        int margin = Math.Min(options.CameraMargin, Math.Max(0, Math.Min(width, height) / 2 - 1));
        int availableWidth = width - margin * 2, availableHeight = height - margin * 2;
        int tileWidth = Math.Clamp(width * options.CameraWidthPercent / 100, 2, availableWidth);
        bool circular = options.CameraShape == CameraOverlayShape.Circle;
        int tileHeight = circular ? tileWidth : Math.Max(2, (int)((long)tileWidth * info.Height / info.Width));
        if (tileHeight > availableHeight)
        {
            tileHeight = availableHeight;
            tileWidth = circular ? tileHeight : Math.Clamp((int)((long)tileHeight * info.Width / info.Height), 2, availableWidth);
        }
        return new(margin, margin, tileWidth, tileHeight);
    }

    /// <summary>An antialiased white disc used as the camera tile's alpha channel.</summary>
    internal static void WriteCircleMask(string path, int size)
    {
        byte[] pixels = new byte[size * size];
        double radius = size / 2d;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                pixels[y * size + x] = (byte)Math.Round(Math.Clamp(radius - Math.Sqrt(Math.Pow(x + 0.5 - radius, 2) + Math.Pow(y + 0.5 - radius, 2)) + 0.5, 0, 1) * 255);
        File.WriteAllBytes(path, [.. System.Text.Encoding.ASCII.GetBytes($"P5\n{size} {size}\n255\n"), .. pixels]);
    }

    private static string[] EncoderArguments(VideoEncoder encoder, string input, string output) =>
        ["-q", "filesrc", "location=" + input, "!", "y4mdec", "!", "queue", "max-size-buffers=8", "max-size-bytes=0", "max-size-time=0",
            "!", "videoconvert", "!", .. encoder.GstElement!, "!", "h264parse", "!", "matroskamux", "!", "filesink", "location=" + output];

    /// <summary>PulseAudio protocol, which PipeWire also serves. Device names equal PipeWire node names.</summary>
    internal static List<string> AudioElements(RecordingOptions options)
    {
        List<string> elements = [];
        void Add(string device, float gain) => elements.AddRange(["pulsesrc", "device=" + device, "client-name=ShareX", "provide-clock=false",
            "buffer-time=100000", "latency-time=10000", "!", "queue", "!", "audioconvert", "!", "audioresample", "!", AudioCaps,
            "!", "volume", "volume=" + gain.ToString(CultureInfo.InvariantCulture)]);
        bool mix = options.CaptureSystemAudio && options.CaptureMicrophone;
        if (options.CaptureSystemAudio)
            Add(string.IsNullOrEmpty(options.SystemAudioDeviceId) ? "@DEFAULT_MONITOR@" : options.SystemAudioDeviceId + ".monitor", options.SystemAudioGain);
        if (mix) elements.AddRange(["!", "queue", "!", "mix."]);
        if (options.CaptureMicrophone)
            Add(string.IsNullOrEmpty(options.MicrophoneDeviceId) ? "@DEFAULT_SOURCE@" : options.MicrophoneDeviceId, options.MicrophoneGain);
        if (mix) elements.AddRange(["!", "queue", "!", "mix.", "audiomixer", "name=mix", "!", AudioCaps]);
        return elements;
    }

    internal static List<string> PortalArguments(RecordingOptions options, IReadOnlyList<PortalStream> streams, Rectangle region,
        int width, int height, int remote, string output)
    {
        Rectangle area = new(region.X, region.Y, width, height);
        PortalStream[] used = streams.Where(stream => stream.Bounds.IntersectsWith(area)).ToArray();
        string rate = $"framerate={Number(options.FramesPerSecond)}/1";
        string final = $"video/x-raw,format={(options.IsGif ? "BGR" : "I420,colorimetry=bt709")},width={width},height={height},{rate}";
        // PipeWire sends frames only when the screen changes. Repeat the last one so a still screen keeps recording.
        string keepalive = Number(Math.Max(1, 1000 / options.FramesPerSecond));
        List<string> arguments = ["-q", "matroskamux", "name=mux", "streamable=true", "!", "filesink", "location=" + output, "buffer-mode=unbuffered", "sync=false"];
        bool composite = used.Length != 1 || !used[0].Bounds.Contains(area);
        if (composite)
            arguments.AddRange(["compositor", "name=screen", "background=black", .. used.SelectMany((stream, i) => new[]
            {
                $"sink_{i}::xpos={Number(Math.Max(0, stream.Bounds.X - area.X))}", $"sink_{i}::ypos={Number(Math.Max(0, stream.Bounds.Y - area.Y))}"
            }), "!", "videoconvert", "!", final, "!", "queue", "!", "mux."]);
        for (int i = 0; i < used.Length; i++)
        {
            Rectangle bounds = used[i].Bounds, part = Rectangle.Intersect(bounds, area);
            arguments.AddRange(["pipewiresrc", "fd=" + Number(remote), "path=" + Number(used[i].Node), "do-timestamp=true", "keepalive-time=" + keepalive,
                "!", "videorate", "!", "videoscale", "!", $"video/x-raw,width={Number(bounds.Width)},height={Number(bounds.Height)},pixel-aspect-ratio=1/1,{rate}",
                "!", "videocrop", $"left={Number(part.Left - bounds.Left)}", $"top={Number(part.Top - bounds.Top)}",
                $"right={Number(bounds.Right - part.Right)}", $"bottom={Number(bounds.Bottom - part.Bottom)}", "!", "videoconvert"]);
            arguments.AddRange(composite ? ["!", "queue", "!", $"screen.sink_{i}"] : ["!", final, "!", "queue", "!", "mux."]);
        }
        if (options.HasAudio) arguments.AddRange([.. AudioElements(options), "!", "queue", "!", "mux."]);
        return arguments;
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    internal static string Seconds(TimeSpan value) => value.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);
}
