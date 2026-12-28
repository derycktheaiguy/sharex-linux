// ShareX Linux: ffmpeg and GStreamer recording behind the Windows recorder's public API. GPL-3.0-or-later.
using ShareX.HelpersLib;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace ShareX.ScreenRecordingLib;

/// <summary>A single recording session. Prepare during a countdown to remove setup from StartAsync.</summary>
public sealed class ScreenRecorder : IDisposable, IAsyncDisposable
{
    private readonly RecordingOptions options;
    private readonly RecordingClock clock = new();
    private readonly object sync = new();
    private readonly CancellationTokenSource stop = new(), abort = new();
    private readonly TaskCompletionSource begin = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource prepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<RecordingResult> completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? worker;
    private bool startRequested, disposed, resumeRequested;
    private Rectangle? resumeRegion;
    private int recording;

    public Task<RecordingResult> Completion => completed.Task;
    public VideoEncoderInfo? Encoder { get; private set; }
    public CameraCaptureInfo? Camera { get; private set; }
    /// <summary>Nonfatal problems. Recording continues or keeps what was already captured.</summary>
    public event Action<string>? Diagnostic;
    /// <summary>GIF encoding progress after capture has stopped, from 0 to 100.</summary>
    public event Action<int>? EncodingProgressChanged;
    public bool IsRecording => Volatile.Read(ref recording) != 0;
    public bool IsPaused => clock.IsPaused;
    public TimeSpan Elapsed => TimeSpan.FromTicks(clock.Elapsed);

    public ScreenRecorder(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        this.options = options with { OutputPath = Path.GetFullPath(options.OutputPath) };
        // A failure is reported by whichever task the caller awaits. The others must not raise unobserved exceptions.
        foreach (Task task in new Task[] { prepared.Task, started.Task, completed.Task })
            _ = task.ContinueWith(static failed => failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (worker == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                worker = Task.Run(RunAsync, CancellationToken.None);
            }
        }
        // Cancellation stops this session, including its capture processes and partially created output.
        using CancellationTokenRegistration registration = cancellationToken.Register(RequestStop);
        await prepared.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (startRequested) throw new InvalidOperationException("A recorder instance can only be started once.");
            startRequested = true;
            begin.TrySetResult();
        }
        using CancellationTokenRegistration registration = cancellationToken.Register(RequestStop);
        await started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Pause()
    {
        lock (sync)
        {
            if (disposed) return;
            resumeRequested = false;
            resumeRegion = null;
            clock.Pause();
            SignalChange();
        }
    }

    public void Resume() => RequestResume(null);

    /// <summary>Resume desktop capture at a new position, keeping the recording's output dimensions.</summary>
    public void Resume(Rectangle region)
    {
        if (options.WindowHandle != 0) throw new InvalidOperationException("Window capture follows its target window rather than a desktop region.");
        int sizeMask = options.IsGif ? -1 : ~1;
        if ((region.Width & sizeMask) != (options.Region.Width & sizeMask) || (region.Height & sizeMask) != (options.Region.Height & sizeMask))
            throw new ArgumentException("Moving the recording region cannot change its output dimensions.", nameof(region));
        RequestResume(region);
    }

    private void RequestResume(Rectangle? region)
    {
        lock (sync)
        {
            if (disposed || !clock.IsPaused) return;
            resumeRegion = region;
            resumeRequested = true;
            SignalChange();
        }
    }

    // Caller holds the lock.
    private void SignalChange()
    {
        changed.TrySetResult();
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Nonblocking stop request, safe from a UI thread. Await StopAsync or Completion to finalize the output.</summary>
    public void RequestStop()
    {
        lock (sync) { if (disposed) return; }
        _ = stop.CancelAsync();
    }

    /// <summary>Discard this recording and cancel any pending GIF encoding.</summary>
    public void RequestAbort()
    {
        lock (sync) { if (disposed) return; }
        _ = abort.CancelAsync();
        RequestStop();
    }

    public Task<RecordingResult> StopAsync()
    {
        lock (sync)
        {
            if (worker == null) throw new InvalidOperationException("The recorder has not been prepared.");
        }
        RequestStop();
        return Completion;
    }

    private async Task RunAsync()
    {
        string? stage = null;
        bool ownsOutput = false;
        PortalScreenCast? portal = null;
        CaptureSegment? segment = null;
        RecordingResult? result = null;
        Exception? failure = null;
        try
        {
            bool wayland = X11.IsWaylandSession;
            string ffmpeg = ToolProcess.Require("ffmpeg", "Screen recording");
            string? gst = ToolProcess.Find("gst-launch-1.0");
            if (gst == null && wayland) ToolProcess.Require("gst-launch-1.0", "Screen recording on Wayland");
            if (gst == null && options.HasAudio) ToolProcess.Require("gst-launch-1.0", "Audio recording");
            string? display = Environment.GetEnvironmentVariable("DISPLAY");
            if (!wayland && string.IsNullOrEmpty(display)) throw new IOException("Screen recording needs an X11 display or a Wayland session.");

            // The sound server silently substitutes another device for a missing one.
            if (options.HasAudio && options.CaptureSystemAudio) RequireDevice(options.SystemAudioDeviceId, AudioCaptureDevices.GetSystemAudioDevices());
            if (options.HasAudio && options.CaptureMicrophone) RequireDevice(options.MicrophoneDeviceId, AudioCaptureDevices.GetMicrophones());

            Rectangle region = options.Region;
            X11Target? target = null;
            if (!wayland) target = X11Capture.GetTarget(options, region);
            else if (options.WindowHandle != 0)
            {
                region = X11Capture.GetWindowBounds(options.WindowHandle);
                if (region.IsEmpty) throw new IOException("The window cannot be recorded. It may be closed or minimized.");
                ReportDiagnostic("On Wayland a window is recorded as the desktop area it covered at the start. Moving or covering it changes the recording.");
            }
            Size size = target?.Area.Size ?? region.Size;
            int sizeMask = options.IsGif ? -1 : ~1;
            int width = size.Width & sizeMask, height = size.Height & sizeMask;
            if (width < 2 || height < 2) throw new IOException("The recording area is too small.");

            string directory = Path.GetDirectoryName(options.OutputPath)!;
            Directory.CreateDirectory(directory);
            // Reserve the name atomically. Never overwrite or delete a pre-existing user file.
            using (new FileStream(options.OutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            ownsOutput = true;
            // Temporary files stay on the output's file system, in a private directory only this session uses.
            string stagePath = Path.Combine(directory, ".sharex-recording-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            stage = stagePath;

            CaptureSettings settings = new(options, ffmpeg, gst, display, stage, width, height)
            {
                Encoder = await VideoEncoder.SelectAsync(ffmpeg, options, width, height, ReportDiagnostic, stop.Token).ConfigureAwait(false)
            };
            Encoder = settings.Encoder.Info;
            if (options.CaptureCamera)
            {
                IReadOnlyList<CameraCaptureDevice> cameras = CameraCaptureDevices.GetCameras();
                CameraCaptureDevice? camera = string.IsNullOrEmpty(options.CameraDeviceId) ? cameras.FirstOrDefault()
                    : cameras.FirstOrDefault(device => device.Id == options.CameraDeviceId);
                if (camera == null) throw new IOException("The selected camera is not available.");
                // USB cameras reach their higher modes only as MJPEG. Raw formats are tried next.
                settings.Camera = (camera.Id, "mjpeg");
                Camera = CaptureSegment.GetCameraInfo(options, camera.Name, "mjpeg");
            }
            if (wayland) portal = await OpenPortalAsync(null, region).ConfigureAwait(false);

            prepared.TrySetResult();
            await begin.Task.WaitAsync(stop.Token).ConfigureAwait(false);

            List<SegmentFile> segments = [];
            segment = await StartFirstSegmentAsync(settings, target, region, portal).ConfigureAwait(false);
            clock.Start(segment.StartTimestamp);
            Volatile.Write(ref recording, 1);
            started.TrySetResult();

            long recorded = 0;
            long audioGaps = 0;
            for (int index = 1; ; index++)
            {
                bool ended = await WaitForPauseAsync(segment, portal, () => audioGaps++).ConfigureAwait(false);
                clock.Pause();
                SegmentFile? file = await segment.FinishAsync(ended ? 0 : clock.PausedAt, abort.Token).ConfigureAwait(false);
                if (file != null)
                {
                    segments.Add(file);
                    recorded += file.Frames * TimeSpan.TicksPerSecond / options.FramesPerSecond;
                }
                else ReportDiagnostic("Part of the recording was not saved. " + segment.Errors);
                TimeSpan remaining = options.Duration > TimeSpan.Zero ? options.Duration - TimeSpan.FromTicks(recorded) : TimeSpan.Zero;
                bool durationReached = options.Duration > TimeSpan.Zero && remaining < TimeSpan.FromSeconds(1d / options.FramesPerSecond);
                if (ended && !durationReached)
                    ReportDiagnostic("Screen capture ended early, because its target closed, changed size or stopped being shared. " + segment.Errors);
                await segment.DisposeAsync().ConfigureAwait(false);
                segment = null;
                if (ended || durationReached || stop.IsCancellationRequested) break;

                (segment, portal, region) = await ResumeAsync(settings, index, portal, region, remaining).ConfigureAwait(false);
                if (segment == null) break;
            }
            clock.Stop();
            Volatile.Write(ref recording, 0);
            if (portal != null) { await portal.DisposeAsync().ConfigureAwait(false); portal = null; }
            abort.Token.ThrowIfCancellationRequested();
            if (segments.Count == 0) throw new IOException("No video frames were recorded.");

            string output = Path.Combine(stage, "output" + (options.IsGif ? ".gif" : ".mp4"));
            await FinalizeAsync(settings, segments, output).ConfigureAwait(false);
            abort.Token.ThrowIfCancellationRequested();
            if (!OwnsReservation()) throw new IOException($"Another program changed '{options.OutputPath}'. The recording was not saved over it.");
            File.Move(output, options.OutputPath, true);
            ownsOutput = false;
            result = new(options.OutputPath, TimeSpan.FromTicks(recorded), segments.Sum(file => file.Frames), segments.Sum(file => file.Dropped),
                audioGaps, settings.Encoder.Info);
        }
        catch (Exception ex)
        {
            failure = abort.IsCancellationRequested && ex is not OperationCanceledException ? new OperationCanceledException("Recording aborted.", ex) : ex;
        }
        clock.Stop();
        Volatile.Write(ref recording, 0);
        try
        {
            if (segment != null) await segment.DisposeAsync().ConfigureAwait(false);
            if (portal != null) await portal.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { ReportDiagnostic("Capture cleanup failed. " + ex.Message); }
        try
        {
            if (stage != null) Directory.Delete(stage, true);
            if (ownsOutput && OwnsReservation()) File.Delete(options.OutputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (failure == null) ReportDiagnostic("Temporary recording files could not be removed. " + ex.Message);
            else failure = new AggregateException("Recording failed and its incomplete output could not be removed.", failure, ex);
        }
        if (failure == null) { completed.TrySetResult(result!); return; }
        prepared.TrySetException(failure); started.TrySetException(failure); completed.TrySetException(failure);
    }

    private static void RequireDevice(string? id, IReadOnlyList<AudioCaptureDevice> devices)
    {
        if (!string.IsNullOrEmpty(id) && devices.All(device => device.Id != id))
            throw new IOException($"The selected audio device '{id}' is not available. Audio recording cannot start.");
    }

    /// <summary>The reserved output is still the empty file this session created.</summary>
    private bool OwnsReservation() => new FileInfo(options.OutputPath) is { Exists: true, Length: 0, LinkTarget: null };

    private async Task<PortalScreenCast> OpenPortalAsync(PortalScreenCast? current, Rectangle region)
    {
        if (current != null)
        {
            if (current.Covers(region)) return current;
            await current.DisposeAsync().ConfigureAwait(false);
        }
        PortalScreenCast portal = await PortalScreenCast.OpenAsync(region, options.IncludeCursor, X11Capture.GetMonitors(), stop.Token).ConfigureAwait(false);
        if (!portal.Covers(region)) ReportDiagnostic("Some of the recording region is on a monitor that was not shared. That part is recorded as black.");
        return portal;
    }

    /// <summary>Starts capture, giving up the camera or the hardware encoder when they are what prevents it.</summary>
    private async Task<CaptureSegment> StartFirstSegmentAsync(CaptureSettings settings, X11Target? target, Rectangle region, PortalScreenCast? portal)
    {
        for (int attempt = 0; ; attempt++)
        {
            // Each attempt uses its own files, so nothing from a failed start is reused.
            try { return await CaptureSegment.StartAsync(settings, 1000 + attempt, target, region, portal, options.Duration, stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                if (settings.Camera is (string device, "mjpeg")) { settings.Camera = (device, ""); Camera = Camera! with { PixelFormat = "automatic" }; }
                else if (settings.Camera != null)
                {
                    settings.Camera = null;
                    Camera = null;
                    ReportDiagnostic("Camera overlay disabled. Screen and audio recording continue. " + ex.Message);
                }
                else if (settings.Encoder.Info.IsHardwareAccelerated)
                {
                    settings.Encoder = VideoEncoder.Software(options.VideoBitrate, options.FramesPerSecond);
                    Encoder = settings.Encoder.Info;
                    ReportDiagnostic("The hardware encoder did not start. Using the libx264 software encoder. " + ex.Message);
                }
                else throw;
            }
        }
    }

    /// <summary>Waits until the user stops or pauses, or capture ends by itself. Returns true for the latter.</summary>
    private async Task<bool> WaitForPauseAsync(CaptureSegment segment, PortalScreenCast? portal, Action onAudioLost)
    {
        Task stopped = Task.Delay(Timeout.Infinite, stop.Token);
        bool audioLost = false;
        while (true)
        {
            Task change;
            lock (sync) change = changed.Task;
            if (stop.IsCancellationRequested || clock.IsPaused) return false;
            if (segment.Exited.IsCompleted || portal?.Closed.IsCompleted == true) return true;
            if (!audioLost && segment.AudioLost)
            {
                audioLost = true;
                onAudioLost();
                ReportDiagnostic("The audio device stopped. The rest of this part is recorded without sound. " + segment.Errors);
            }
            // The timer only notices a lost audio device. Everything else has its own signal.
            await Task.WhenAny(stopped, change, segment.Exited, portal?.Closed ?? stopped, Task.Delay(1000)).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for a resume request and starts the next segment. Returns no segment when recording stops instead.</summary>
    private async Task<(CaptureSegment?, PortalScreenCast?, Rectangle)> ResumeAsync(CaptureSettings settings, int index, PortalScreenCast? portal,
        Rectangle region, TimeSpan remaining)
    {
        while (true)
        {
            Task change;
            bool requested;
            Rectangle? requestedRegion;
            lock (sync) { change = changed.Task; requested = resumeRequested; requestedRegion = resumeRegion; }
            try
            {
                if (!requested)
                {
                    await change.WaitAsync(stop.Token).ConfigureAwait(false);
                    continue;
                }
                region = requestedRegion ?? region;
                X11Target? target = null;
                if (portal == null) target = X11Capture.GetTarget(options, region);
                else portal = await OpenPortalAsync(portal, region).ConfigureAwait(false);
                if (target != null && ((target.Area.Width < settings.Width) || (target.Area.Height < settings.Height)))
                    throw new IOException("The window became smaller while recording was paused.");
                CaptureSegment segment = await CaptureSegment.StartAsync(settings, index, target, region, portal, remaining, stop.Token).ConfigureAwait(false);
                lock (sync)
                {
                    // Media time stays paused until the new segment has a frame. A later pause or resume request wins.
                    if (resumeRequested && resumeRegion == requestedRegion)
                    {
                        clock.Resume(segment.StartTimestamp);
                        resumeRequested = false;
                        resumeRegion = null;
                        return (segment, portal, region);
                    }
                }
                await segment.DisposeAsync().ConfigureAwait(false);
                foreach (string file in Directory.GetFiles(settings.Stage, $"*{index}.*").Where(file => IsSegmentFile(file, index))) File.Delete(file);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, portal, region); }
            catch (Exception ex) when (ex is IOException or TimeoutException or ArgumentException or OperationCanceledException)
            {
                // Keep what was recorded before the pause rather than discarding it.
                ReportDiagnostic("Recording could not resume and was ended. " + ex.Message);
                return (null, portal, region);
            }
        }
    }

    private static bool IsSegmentFile(string path, int index) =>
        Path.GetFileNameWithoutExtension(path).TrimStart("abcdefghijklmnopqrstuvwxyz".ToCharArray()) == index.ToString(CultureInfo.InvariantCulture);

    private async Task FinalizeAsync(CaptureSettings settings, List<SegmentFile> segments, string output)
    {
        string list = Path.Combine(settings.Stage, "segments.txt");
        StringBuilder text = new("ffconcat version 1.0\n");
        string Length(SegmentFile file) => CaptureSegment.Seconds(TimeSpan.FromTicks(file.Frames * TimeSpan.TicksPerSecond / options.FramesPerSecond));
        // Half a frame early, so rounded container timestamps cannot let an extra frame through.
        string Outpoint(SegmentFile file) => CaptureSegment.Seconds(TimeSpan.FromSeconds((file.Frames - 0.5) / options.FramesPerSecond));
        // Names are relative to the list and generated here, so they need no escaping.
        foreach (SegmentFile file in segments) text.Append(CultureInfo.InvariantCulture, $"file {Path.GetFileName(file.Video)}\noutpoint {Outpoint(file)}\nduration {Length(file)}\n");
        await File.WriteAllTextAsync(list, text.ToString(), abort.Token).ConfigureAwait(false);
        if (options.IsGif)
        {
            await GifEncoder.EncodeAsync(settings.Ffmpeg, list, output, settings.Width, settings.Height, options.FramesPerSecond,
                segments.Sum(file => file.Frames), ReportEncodingProgress, abort.Token).ConfigureAwait(false);
            return;
        }
        List<string> arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", list];
        if (options.HasAudio)
        {
            // Pad or trim each part to its video length, so pauses cannot shift the sound.
            StringBuilder graph = new();
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].Audio is string audio) arguments.AddRange(["-i", audio]);
                else arguments.AddRange(["-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"]);
                graph.Append(CultureInfo.InvariantCulture, $"[{i + 1}:a]apad,atrim=duration={Length(segments[i])}[a{i}];");
            }
            for (int i = 0; i < segments.Count; i++) graph.Append(CultureInfo.InvariantCulture, $"[a{i}]");
            graph.Append(CultureInfo.InvariantCulture, $"concat=n={segments.Count}:v=0:a=1[a]");
            arguments.AddRange(["-filter_complex", graph.ToString(), "-map", "0:v:0", "-map", "[a]", "-c:a", "aac",
                "-b:a", options.AudioBitrate.ToString(CultureInfo.InvariantCulture)]);
        }
        else arguments.AddRange(["-map", "0:v:0"]);
        // Matroska rounds timestamps to milliseconds. No encoder here reorders frames, so number them to restore the exact rate.
        arguments.AddRange(["-c:v", "copy", "-bsf:v", $"setts=ts=N:duration=1:time_base=1/{options.FramesPerSecond.ToString(CultureInfo.InvariantCulture)}," +
            "h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0",
            "-movflags", "+faststart", output]);
        await ToolProcess.RunAsync(settings.Ffmpeg, arguments, abort.Token).ConfigureAwait(false);
    }

    private void ReportDiagnostic(string message)
    {
        try { Diagnostic?.Invoke(message.Trim()); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void ReportEncodingProgress(int progress)
    {
        try { EncodingProgressChanged?.Invoke(progress); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public void Dispose()
    {
        lock (sync) { if (disposed) return; }
        RequestStop();
        worker?.GetAwaiter().GetResult();
        // The token sources have no timers or wait handles, so later RequestStop calls stay safe without disposing them.
        lock (sync) disposed = true;
    }

    public async ValueTask DisposeAsync()
    {
        RequestStop();
        if (worker != null) await worker.ConfigureAwait(false);
        Dispose();
    }
}
