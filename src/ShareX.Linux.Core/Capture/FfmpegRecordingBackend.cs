using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ShareX.Linux.Core.Capture;

/// <summary>Records the entire X11 root screen using a system ffmpeg executable.</summary>
internal sealed class FfmpegRecordingBackend : IRecordingBackend
{
    internal sealed record Input(string[] Arguments, int Width, int Height, bool HasAudio);

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PipeDrainTimeout = TimeSpan.FromMilliseconds(500);
    private const string WaylandError = "Screen recording is not supported on Wayland, including through XWayland. Use a native X11 session.";

    private readonly Func<(string? Display, string? Error)> _session;
    private readonly Func<string?> _findFfmpeg;
    private readonly Func<string?, RecordingTarget, Input> _getInput;

    internal FfmpegRecordingBackend() : this(
        () => LocalX11Session(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("DISPLAY"),
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("WAYLAND_SOCKET")),
        () => ExternalToolCaptureBackend.FindOnPath("ffmpeg"), (display, target) => GetX11Input(display!, target))
    {
    }

    internal FfmpegRecordingBackend(Func<string?> sessionError, Func<string?> findFfmpeg, Func<Input> getInput)
        : this(() => (null, sessionError()), findFfmpeg, (_, _) => getInput()) { }

    private FfmpegRecordingBackend(Func<(string? Display, string? Error)> session, Func<string?> findFfmpeg,
        Func<string?, RecordingTarget, Input> getInput)
    {
        _session = session;
        _findFfmpeg = findFfmpeg;
        _getInput = getInput;
    }

    public string? UnavailableReason => _session().Error ?? FfmpegError(_findFfmpeg());

    private static string? FfmpegError(string? path)
    {
        if (path is not null && (OperatingSystem.IsWindows() ||
            (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
        {
            return null;
        }

        return "Install ffmpeg with x11grab, libx264 (MP4), and GIF support and make it available on PATH.";
    }

    internal static (string? Display, string? Error) LocalX11Session(bool linux, string? display, string? sessionType,
        string? waylandDisplay, string? waylandSocket)
    {
        string? local = X11CaptureBackend.LocalScrollingDisplay(linux, display, sessionType, waylandDisplay, waylandSocket);
        if (local is not null)
        {
            return (local, null);
        }

        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(waylandDisplay) || !string.IsNullOrWhiteSpace(waylandSocket))
        {
            return (null, WaylandError);
        }

        return (null, "Screen recording requires a native Linux X11 session with an active local display.");
    }

    public async Task RecordAsync(RecordingFormat format, RecordingTarget target, Func<int, int, string> stageOutput,
        long maxOutputBytes, Task stopRequested, Action onStarted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string? display, string? sessionError) = _session();
        if (sessionError is not null)
        {
            throw new RecordingException(sessionError);
        }

        string? ffmpeg = _findFfmpeg();
        if (FfmpegError(ffmpeg) is { } ffmpegError)
        {
            throw new RecordingException(ffmpegError);
        }

        Input input = _getInput(display, target);
        // H.264 yuv420p needs even dimensions. Pad, rather than crop, odd X11 roots.
        string path = format == RecordingFormat.Mp4
            ? stageOutput(input.Width + input.Width % 2, input.Height + input.Height % 2)
            : stageOutput(input.Width, input.Height);
        var start = new ProcessStartInfo
        {
            FileName = ffmpeg!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        // GIF does not carry audio; record video only.
        bool hasAudio = format == RecordingFormat.Mp4 && input.HasAudio;
        string[] encoding = format == RecordingFormat.Mp4
            ? ["-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "ultrafast",
                "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart"]
            : ["-vf", "fps=10", "-c:v", "gif", "-loop", "0"];
        if (hasAudio)
        {
            encoding = encoding.Concat(["-c:a", "aac", "-b:a", "128k"]).ToArray();
        }
        string[] mapArgs;
        if (hasAudio)
        {
            mapArgs = ["-map", "0:v:0", "-map", "1:a:0"];
        }
        else
        {
            mapArgs = ["-map", "0:v:0", "-an"];
        }
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-xerror", "-nostats",
                     "-stats_period", "0.2", "-progress", "pipe:1", "-stdin", "-n" }
                  .Concat(input.Arguments).Concat(mapArgs).Concat(encoding)
                  .Concat(["-fs", maxOutputBytes.ToString(CultureInfo.InvariantCulture), path]))
        {
            start.ArgumentList.Add(arg);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using Process process = StartProcess(start);
        using StreamWriter stdin = process.StandardInput;
        using StreamReader stdout = process.StandardOutput;
        using StreamReader stderr = process.StandardError;
        using var readerDeadline = new CancellationTokenSource();
        using var exitWait = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task progress = ReadProgressAsync(stdout, ready, minimumFrames: format == RecordingFormat.Gif ? 2 : 1,
            readerDeadline.Token);
        Task<string> diagnostics = ReadDiagnosticsAsync(stderr, readerDeadline.Token);
        Task exited = process.WaitForExitAsync(exitWait.Token);

        async Task<string> FinishReadersAsync()
        {
            // A descendant can hold either pipe open after the encoder exits. Cancel the reads
            // themselves, not just the wait for their tasks, before disposing the pipe handles.
            readerDeadline.CancelAfter(PipeDrainTimeout);
            await Task.WhenAll(progress, diagnostics).ConfigureAwait(false);
            return await diagnostics.ConfigureAwait(false);
        }

        try
        {
            if (await Task.WhenAny(ready.Task, exited).WaitAsync(StartupTimeout, cancellationToken).ConfigureAwait(false) == exited ||
                exited.IsCompleted)
            {
                throw new RecordingException("ffmpeg exited during startup. " + await FinishReadersAsync().ConfigureAwait(false));
            }

            cancellationToken.ThrowIfCancellationRequested();
            onStarted();
            if (await Task.WhenAny(stopRequested, exited).WaitAsync(cancellationToken).ConfigureAwait(false) == exited ||
                exited.IsCompleted)
            {
                throw new RecordingException("ffmpeg exited before Stop. " + await FinishReadersAsync().ConfigureAwait(false));
            }

            await stopRequested.ConfigureAwait(false);
            using var stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopDeadline.CancelAfter(StopTimeout);
            // q makes ffmpeg drain the encoder and write the container trailer. Kill is discard-only.
            await stdin.WriteLineAsync("q".AsMemory(), stopDeadline.Token).ConfigureAwait(false);
            await stdin.FlushAsync(stopDeadline.Token).ConfigureAwait(false);
            await exited.WaitAsync(stopDeadline.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new RecordingException($"ffmpeg could not finalize the recording (exit {process.ExitCode}). " +
                    await FinishReadersAsync().ConfigureAwait(false));
            }
        }
        catch (TimeoutException ex)
        {
            throw new RecordingException("ffmpeg did not start recording in time.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RecordingException("ffmpeg did not finalize the recording in time. The recording was discarded.", ex);
        }
        catch (IOException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new RecordingException("Could not communicate with ffmpeg. The recording was discarded.", ex);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    catch (Win32Exception) when (process.HasExited) { }
                }

                await exited.WaitAsync(StopTimeout).ConfigureAwait(false);
            }
            finally
            {
                exitWait.Cancel();
                try { await FinishReadersAsync().ConfigureAwait(false); }
                catch (IOException) { /* Do not replace the recording outcome with a pipe cleanup error. */ }
            }
        }
    }

    private static Process StartProcess(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new RecordingException("ffmpeg did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new RecordingException("Could not run ffmpeg. Check that it is installed and executable on PATH.", ex);
        }
    }

    private static async Task ReadProgressAsync(StreamReader reader, TaskCompletionSource ready, int minimumFrames,
        CancellationToken drainDeadline)
    {
        try
        {
            while (await reader.ReadLineAsync(drainDeadline).ConfigureAwait(false) is { } line)
            {
                if (!ready.Task.IsCompleted && line.StartsWith("frame=", StringComparison.Ordinal) &&
                    int.TryParse(line.AsSpan(6), out int frames) && frames >= minimumFrames)
                {
                    ready.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) when (drainDeadline.IsCancellationRequested) { }
    }

    private static async Task<string> ReadDiagnosticsAsync(StreamReader reader, CancellationToken drainDeadline)
    {
        const int limit = 2048;
        char[] buffer = new char[limit];
        string tail = "";
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), drainDeadline).ConfigureAwait(false)) != 0)
            {
                tail += new string(buffer, 0, count);
                if (tail.Length > limit) tail = tail[^limit..];
            }
        }
        catch (OperationCanceledException) when (drainDeadline.IsCancellationRequested) { }
        return tail.Trim();
    }

    private static Input GetX11Input(string displayName, RecordingTarget target)
    {
        try
        {
            IntPtr display = XOpenDisplay(displayName);
            if (display == IntPtr.Zero)
            {
                throw new RecordingException("The X11 display could not be opened.");
            }

            try
            {
                if (X11CaptureBackend.IsXWayland(display))
                {
                    throw new RecordingException(WaylandError);
                }

                int screen = XDefaultScreen(display);
                int rootWidth = XDisplayWidth(display, screen);
                int rootHeight = XDisplayHeight(display, screen);
                if (rootWidth <= 0 || rootHeight <= 0)
                {
                    throw new RecordingException("The X11 screen size could not be determined.");
                }

                return BuildInputArgs(displayName, target, rootWidth, rootHeight);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (DllNotFoundException ex)
        {
            throw new RecordingException("Screen recording requires the X11 client library (libX11).", ex);
        }
    }

    /// <summary>Builds the x11grab input arguments for a recording target. Pure and testable without a display.</summary>
    internal static Input BuildInputArgs(string displayName, RecordingTarget target, int rootWidth, int rootHeight)
    {
        int x = target.X;
        int y = target.Y;
        int width = target.Width;
        int height = target.Height;
        if (target.Scope == RecordingScope.Fullscreen)
        {
            x = 0;
            y = 0;
            width = rootWidth;
            height = rootHeight;
        }
        else
        {
            if (width <= 0 || height <= 0 || x < 0 || y < 0 ||
                x + width > rootWidth || y + height > rootHeight)
            {
                throw new RecordingException("The recording region is outside the display.");
            }
        }

        var args = new List<string>
        {
            "-f", "x11grab", "-framerate", "30", "-video_size", $"{width}x{height}",
            "-i", target.Scope == RecordingScope.Fullscreen ? displayName : $"{displayName}+{x},{y}",
        };
        bool hasAudio = false;
        if (!string.IsNullOrWhiteSpace(target.AudioDevice))
        {
            args.AddRange(["-f", "alsa", "-i", target.AudioDevice]);
            hasAudio = true;
        }
        return new(args.ToArray(), width, height, hasAudio);
    }

    /// <summary>Enumerates ALSA capture devices usable with ffmpeg's alsa input (e.g. "hw:2,0").</summary>
    public static IReadOnlyList<string> EnumerateAlsaCaptureDevices()
    {
        var devices = new List<string>();
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "arecord",
                ArgumentList = { "-l" },
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start);
            if (process is null) return devices;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) return devices;

            // arecord -l prints:
            //   card 2: Generic_1 [HD-Audio Generic], device 0: ALC1220 Analog [ALC1220 Analog]
            foreach (Match match in Regex.Matches(output,
                         @"card (\d+):[^\n]*?device (\d+):[^\n]*"))
            {
                devices.Add($"hw:{match.Groups[1].Value},{match.Groups[2].Value}");
            }
        }
        catch
        {
            // arecord not available or not executable; no ALSA devices to list.
        }
        return devices;
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string displayName);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XDefaultScreen(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XDisplayWidth(IntPtr display, int screen);

    [DllImport("libX11.so.6")]
    private static extern int XDisplayHeight(IntPtr display, int screen);
}
