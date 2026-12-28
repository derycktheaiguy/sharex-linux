using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;
using Xunit.Abstractions;

namespace ShareX.Linux.Core.Tests;

public sealed class RecordingTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("sharex-recording-tests-");
    private readonly ITestOutputHelper _output;

    public RecordingTests(ITestOutputHelper output) => _output = output;

    private AppConfig Config => new()
    {
        CaptureDirectory = Path.Combine(_temp.FullName, "library"),
        FilenamePattern = "clip-%width-%height",
        SubfolderPattern = "recordings",
        AfterCapture = AfterCaptureAction.Upload,
    };

    private string HistoryPath => Path.Combine(_temp.FullName, "history.json");

    [Theory]
    [InlineData(RecordingFormat.Mp4, ".mp4")]
    [InlineData(RecordingFormat.Gif, ".gif")]
    public async Task PublishesOnlyOnStopAndKeepsExistingMedia(RecordingFormat format, string extension)
    {
        AppConfig config = Config;
        string libraryFolder = Path.Combine(config.CaptureDirectory, "recordings");
        Directory.CreateDirectory(libraryFolder);
        string original = Path.Combine(libraryFolder, "clip-320-240" + extension);
        File.WriteAllText(original, "previous recording");
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => config, history, new FakeBackend());
        var started = Signal();
        var stop = Signal();
        using var cancel = new CancellationTokenSource(Timeout);
        Task<HistoryEntry> recording = service.RecordAsync(format, RecordingTarget.Fullscreen(320, 240), stop.Task, () => started.SetResult(), cancel.Token);

        await started.Task.WaitAsync(Timeout);
        Assert.Empty(history.Entries);
        Assert.Equal(original, Assert.Single(Directory.GetFiles(libraryFolder)));
        string staging = Assert.Single(Directory.GetDirectories(libraryFolder));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(staging));
        }
        await Assert.ThrowsAsync<RecordingException>(() => service.RecordAsync(format, RecordingTarget.Fullscreen(320, 240), stop.Task, () => { }));
        stop.SetResult();
        HistoryEntry saved = await recording.WaitAsync(Timeout);

        Assert.Equal(Path.Combine(libraryFolder, "clip-320-240 (2)" + extension), saved.FilePath);
        Assert.Equal("previous recording", File.ReadAllText(original));
        Assert.Equal("encoded media", File.ReadAllText(saved.FilePath));
        Assert.Empty(Directory.GetDirectories(libraryFolder));
        HistoryEntry fromDisk = Assert.Single(new HistoryStore(HistoryPath).Entries);
        Assert.Equal(saved.FilePath, fromDisk.FilePath);
        Assert.Equal(format, fromDisk.RecordingFormat);
        Assert.Equal((320, 240, 13L), (fromDisk.Width, fromDisk.Height, fromDisk.SizeBytes));
        Assert.True(fromDisk.IsRecording);
        Assert.Null(fromDisk.Url);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(saved.FilePath));
        }
    }

    [Fact]
    public async Task CancelAndFinalizeFailureDiscardStagingAndAllowANewSession()
    {
        var history = new HistoryStore(HistoryPath);
        var backend = new FakeBackend();
        var service = new RecordingService(() => Config, history, backend);
        using var cancel = new CancellationTokenSource(Timeout);
        var started = Signal();
        var stop = Signal();
        Task<HistoryEntry> canceled = service.RecordAsync(RecordingFormat.Gif, RecordingTarget.Fullscreen(320, 240), stop.Task, () => started.SetResult(), cancel.Token);
        await started.Task.WaitAsync(Timeout);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceled.WaitAsync(Timeout));
        AssertNothingPublished(history);

        backend.FailFinalization = true;
        await Assert.ThrowsAsync<RecordingException>(() =>
            service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Task.CompletedTask, () => { }));
        AssertNothingPublished(history);

        backend.FailFinalization = false;
        HistoryEntry saved = await service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Task.CompletedTask, () => { });
        Assert.True(File.Exists(saved.FilePath));
        Assert.Single(history.Entries);
    }

    [Fact]
    public async Task FailedHistoryWriteDoesNotLeaveMediaOrAnInMemoryEntry()
    {
        Directory.CreateDirectory(HistoryPath);
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history, new FakeBackend());

        Exception? error = await Record.ExceptionAsync(() =>
            service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Task.CompletedTask, () => { }));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        AssertNothingPublished(history);
    }

    [Fact]
    public void LegacyHistoryDistinguishesStillGifFromMp4AndPreferenceRoundTrips()
    {
        File.WriteAllText(HistoryPath, """{"entries":[{"filePath":"still.gif"},{"filePath":"clip.MP4"}]}""");
        IReadOnlyList<HistoryEntry> entries = new HistoryStore(HistoryPath).Entries;
        Assert.False(entries[0].IsRecording);
        Assert.True(entries[1].IsRecording);
        string path = Path.Combine(_temp.FullName, "config.json");
        File.WriteAllText(path, """{"recordAsGif":true,"recordingWidth":900,"recordingOffsetX":37}""");
        var store = new ConfigStore(path);
        ConfigLoadResult loaded = store.Load();
        Assert.Empty(loaded.Warnings);
        Assert.True(loaded.Config.RecordAsGif);
        store.Save(loaded.Config);
        Assert.True(store.Load().Config.RecordAsGif);
        Assert.DoesNotContain("recordingWidth", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true, ":16", "x11", null, null, "unix/:16", null)]
    [InlineData(true, "unix:16.1", null, null, null, "unix/:16.1", null)]
    [InlineData(true, "unix/:16", null, null, null, "unix/:16", null)]
    [InlineData(true, ":16", "Wayland", null, null, null, "Wayland")]
    [InlineData(true, ":16", "x11", "wayland-1", null, null, "Wayland")]
    [InlineData(true, ":16", null, null, "12", null, "Wayland")]
    [InlineData(true, null, null, null, null, null, "active local display")]
    [InlineData(false, ":16", null, null, null, null, "Linux X11")]
    [InlineData(true, "localhost:10.0", "x11", null, null, null, "local display")]
    [InlineData(true, "tcp/:16", "x11", null, null, null, "local display")]
    [InlineData(true, ":16+10,20", "x11", null, null, null, "local display")]
    [InlineData(true, ":16\n", "x11", null, null, null, "local display")]
    public void AcceptsOnlyNativeLinuxX11(bool linux, string? display, string? session, string? wayland,
        string? socket, string? local, string? reason)
    {
        (string? actualDisplay, string? error) = FfmpegRecordingBackend.LocalX11Session(linux, display, session, wayland, socket);
        Assert.Equal(local, actualDisplay);
        if (reason is null) Assert.Null(error);
        else Assert.Contains(reason, error);
    }

    [Theory]
    [InlineData("startup", "during startup")]
    [InlineData("stop-failure", "could not finalize")]
    [InlineData("stop-success", null)]
    [InlineData("cancel", null)]
    public async Task EncoderCleanupDoesNotWaitForChildHeldOutputPipes(string mode, string? expectedError)
    {
        if (!OperatingSystem.IsLinux()) return;

        string script = Path.Combine(_temp.FullName, "fake-ffmpeg");
        string childPidFile = Path.Combine(_temp.FullName, "child.pid");
        // The child inherits both pipes. Except on Cancel it outlives the encoder, so waiting for
        // EOF (or only killing the encoder) would exceed the test timeout.
        File.WriteAllText(script, $$"""
            #!/bin/sh
            sleep 12 &
            printf '%s\n' "$!" > '{{childPidFile}}'
            printf 'fixture diagnostic\n' >&2
            if [ '{{mode}}' = startup ]; then exit 1; fi
            printf 'frame=1\n'
            read -r command
            [ "$command" = q ] && [ '{{mode}}' = stop-success ]
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var backend = new FfmpegRecordingBackend(() => null, () => script, () => new([], 16, 16, false));
        var started = Signal();
        var stop = Signal();
        using var cancel = new CancellationTokenSource(Timeout);
        TimeSpan prompt = TimeSpan.FromSeconds(5);
        Task recording = backend.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240),
            (_, _) => Path.Combine(_temp.FullName, "unused.mp4"),
            1024, stop.Task, () => started.SetResult(), cancel.Token);
        try
        {
            if (mode != "startup")
            {
                await await Task.WhenAny(started.Task, recording).WaitAsync(prompt);
                if (mode == "cancel") cancel.Cancel();
                else stop.SetResult();
            }

            if (expectedError is not null)
            {
                var error = await Assert.ThrowsAsync<RecordingException>(() => recording.WaitAsync(prompt));
                Assert.Contains(expectedError, error.Message);
                Assert.Contains("fixture diagnostic", error.Message);
            }
            else if (mode == "cancel")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recording.WaitAsync(prompt));
            }
            else
            {
                await recording.WaitAsync(prompt);
            }
        }
        finally
        {
            cancel.Cancel();
            if (File.Exists(childPidFile) && int.TryParse(File.ReadAllText(childPidFile), out int pid))
            {
                try { using var child = Process.GetProcessById(pid); child.Kill(); }
                catch (ArgumentException) { /* Child already exited. */ }
                catch (InvalidOperationException) { /* Child exited between lookup and kill. */ }
            }
        }
    }

    [Fact]
    public async Task MissingFfmpegIsDeterministicAndDoesNotProbeDisplay()
    {
        var backend = new FfmpegRecordingBackend(() => null, () => null, () => throw new InvalidOperationException());
        Assert.Contains("PATH", backend.UnavailableReason);
        var error = await Assert.ThrowsAsync<RecordingException>(() => backend.RecordAsync(RecordingFormat.Mp4,
            RecordingTarget.Fullscreen(320, 240),
            (_, _) => throw new InvalidOperationException(), 1024, Task.CompletedTask, () => { }, CancellationToken.None));
        Assert.Equal(backend.UnavailableReason, error.Message);
    }

    [SyntheticFfmpegTheory]
    [InlineData(RecordingFormat.Mp4, "h264", 162, 122)]
    [InlineData(RecordingFormat.Gif, "gif", 161, 121)]
    public async Task RealFfmpegStopsAndWritesDecodableMultipleFrameMedia(RecordingFormat format, string codec, int width, int height)
    {
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history, SyntheticBackend());
        using var cancel = new CancellationTokenSource(Timeout);
        var started = Signal();
        var stop = Signal();
        Task<HistoryEntry> recording = service.RecordAsync(format, RecordingTarget.Fullscreen(320, 240), stop.Task, () => started.SetResult(), cancel.Token);
        await AwaitStartAsync(started.Task, recording);
        await Task.Delay(850, cancel.Token);
        stop.SetResult();
        HistoryEntry result = await recording.WaitAsync(Timeout);

        string probe = Path.Combine(Path.GetDirectoryName(FfmpegPath!)!, "ffprobe");
        var start = new ProcessStartInfo(probe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-v", "error", "-count_frames", "-show_streams", "-show_format", "-of", "json", result.FilePath })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(cancel.Token);
        Assert.Equal(0, process.ExitCode);
        Assert.Empty(await stderr);
        using JsonDocument parsed = JsonDocument.Parse(await stdout);
        JsonElement stream = Assert.Single(parsed.RootElement.GetProperty("streams").EnumerateArray());
        Assert.Equal(codec, stream.GetProperty("codec_name").GetString());
        Assert.Equal(width, stream.GetProperty("width").GetInt32());
        Assert.Equal(height, stream.GetProperty("height").GetInt32());
        Assert.Equal((width, height), (result.Width, result.Height));
        int frames = int.Parse(stream.GetProperty("nb_read_frames").GetString()!, CultureInfo.InvariantCulture);
        double duration = double.Parse(parsed.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        Assert.True(frames > 1);
        Assert.InRange(duration, 0.7, 5);
        _output.WriteLine($"ffprobe: {codec}, {width}x{height}, {frames} decoded frames, {duration:F3} seconds");
        Assert.Equal(result.FilePath, Assert.Single(new HistoryStore(HistoryPath).Entries).FilePath);
        Assert.Equal(result.FilePath, Assert.Single(Directory.GetFiles(Config.CaptureDirectory, "*", SearchOption.AllDirectories)));
    }

    [SyntheticFfmpegTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealFfmpegCancellationOrUnrequestedExitNeverPublishes(bool spontaneousExit)
    {
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history,
            SyntheticBackend(spontaneousExit ? "testsrc=size=161x121:rate=30:duration=1.5" : TestSource));
        using var cancel = new CancellationTokenSource(Timeout);
        var started = Signal();
        var stop = Signal();
        Task<HistoryEntry> recording = service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), stop.Task, () => started.SetResult(), cancel.Token);
        await AwaitStartAsync(started.Task, recording);
        if (spontaneousExit)
        {
            RecordingException error = await Assert.ThrowsAsync<RecordingException>(async () => await recording.WaitAsync(Timeout));
            Assert.Contains("before Stop", error.Message);
        }
        else
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await recording.WaitAsync(Timeout));
        }
        AssertNothingPublished(history);
    }

    private void AssertNothingPublished(HistoryStore history)
    {
        Assert.Empty(history.Entries);
        Assert.Empty(new HistoryStore(HistoryPath).Entries);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Config.CaptureDirectory, "recordings")));
    }

    private const string TestSource = "testsrc=size=161x121:rate=30";
    private static string? FfmpegPath => Environment.GetEnvironmentVariable("SHAREX_TEST_FFMPEG");

    private static FfmpegRecordingBackend SyntheticBackend(string source = TestSource) => new(() => null,
        () => FfmpegPath, () => new(["-re", "-f", "lavfi", "-i", source], 161, 121, false));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task AwaitStartAsync(Task started, Task recording) =>
        await await Task.WhenAny(started, recording).WaitAsync(Timeout);

    [Fact]
    public async Task RecordingLeavesExistingStagingAndUnrelatedDataAlone()
    {
        AppConfig config = Config;
        string root = config.CaptureDirectory;
        string lookalike = Path.Combine(root, ".sharex-recording-backups", "nested");
        string stale = Path.Combine(root, "recordings", $".sharex-recording-{Guid.NewGuid():N}");
        Directory.CreateDirectory(lookalike);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stale);
        else Directory.CreateDirectory(stale, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string pending = Path.Combine(stale, "pending.mp4");
        string backup = Path.Combine(lookalike, "keep.txt");
        File.WriteAllText(pending, "another session or crash remnant");
        File.WriteAllText(backup, "do not delete");

        var service = new RecordingService(() => config, new HistoryStore(HistoryPath), new FakeBackend());
        await service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Task.CompletedTask, () => { });

        Assert.Equal("another session or crash remnant", File.ReadAllText(pending));
        Assert.Equal("do not delete", File.ReadAllText(backup));
        Assert.Equal(stale, Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(stale)!)));
    }

    [Fact]
    public async Task RecordingDurationLimitCancelsEncoderAndDoesNotPublish()
    {
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history, new FakeBackend(), maxDuration: TimeSpan.FromMilliseconds(300));
        Task<HistoryEntry> recording = service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Signal().Task, () => { });
        var error = await Assert.ThrowsAsync<RecordingException>(() => recording.WaitAsync(Timeout));
        Assert.Contains("duration limit", error.Message);
        AssertNothingPublished(history);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(13)]
    public async Task FinalSizeAtOrAboveCapIsRejectedEvenAfterStop(long maxBytes)
    {
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history, new FakeBackend(), maxOutputBytes: maxBytes);
        var error = await Assert.ThrowsAsync<RecordingException>(() =>
            service.RecordAsync(RecordingFormat.Mp4, RecordingTarget.Fullscreen(320, 240), Task.CompletedTask, () => { }));
        Assert.Contains("size limit", error.Message);
        AssertNothingPublished(history);
    }

    [SyntheticFfmpegTheory]
    [InlineData(RecordingFormat.Mp4)]
    [InlineData(RecordingFormat.Gif)]
    public async Task InfiniteFfmpegInputStopsAtSmallByteCapWithoutStopRequest(RecordingFormat format)
    {
        var history = new HistoryStore(HistoryPath);
        var service = new RecordingService(() => Config, history, SyntheticBackend(), maxOutputBytes: 8 * 1024);
        using var cancel = new CancellationTokenSource(Timeout);
        // No Stop, finite input or recording deadline can end the encoder before the test timeout.
        Task<HistoryEntry> recording = service.RecordAsync(format, RecordingTarget.Fullscreen(320, 240), Signal().Task, () => { }, cancel.Token);
        var error = await Assert.ThrowsAsync<RecordingException>(() => recording.WaitAsync(Timeout));
        Assert.Contains("size limit", error.Message);
        AssertNothingPublished(history);
    }

    public void Dispose() => _temp.Delete(recursive: true);

    private sealed class SyntheticFfmpegTheoryAttribute : TheoryAttribute
    {
        public SyntheticFfmpegTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(FfmpegPath))
                Skip = "Set SHAREX_TEST_FFMPEG to an absolute ffmpeg path with ffprobe next to it. The input is synthetic, never a desktop.";
        }
    }

    private sealed class FakeBackend : IRecordingBackend
    {
        public string? UnavailableReason => null;
        public bool FailFinalization { get; set; }

        public async Task RecordAsync(RecordingFormat format, RecordingTarget target, Func<int, int, string> stageOutput,
            long maxOutputBytes, Task stopRequested, Action onStarted, CancellationToken cancellationToken)
        {
            string file = stageOutput(320, 240);
            await File.WriteAllTextAsync(file, "encoded media", cancellationToken);
            onStarted();
            await stopRequested.WaitAsync(cancellationToken);
            if (FailFinalization) throw new RecordingException("The encoder could not finalize its output.");
        }
    }

    [Theory]
    [InlineData(RecordingScope.Fullscreen, 0, 0, 1920, 1080, ":99", 1920, 1080, ":99")]
    [InlineData(RecordingScope.Region, 100, 200, 100, 200, ":99", 1920, 1080, ":99+100,200")]
    [InlineData(RecordingScope.Region, 0, 0, 320, 240, ":0", 320, 240, ":0+0,0")]
    public void BuildInputArgsFullscreenAndRegion(RecordingScope scope, int x, int y, int width, int height,
        string display, int rootWidth, int rootHeight, string expectedInput)
    {
        RecordingTarget target = scope == RecordingScope.Fullscreen
            ? RecordingTarget.Fullscreen(rootWidth, rootHeight)
            : RecordingTarget.Region(x, y, width, height);
        FfmpegRecordingBackend.Input input = FfmpegRecordingBackend.BuildInputArgs(display, target, rootWidth, rootHeight);

        Assert.Equal("-f", input.Arguments[0]);
        Assert.Equal("x11grab", input.Arguments[1]);
        Assert.Equal("-i", input.Arguments[^2]);
        Assert.Equal(expectedInput, input.Arguments[^1]);
        Assert.Equal(width, input.Width);
        Assert.Equal(height, input.Height);
    }

    [Fact]
    public void BuildInputArgsRegionRejectsOutsideDisplay()
    {
        RecordingTarget target = RecordingTarget.Region(1900, 0, 100, 100);
        var ex = Assert.Throws<RecordingException>(() =>
            FfmpegRecordingBackend.BuildInputArgs(":99", target, 1920, 1080));
        Assert.Contains("outside the display", ex.Message);
    }

    [Fact]
    public void BuildInputArgsRegionRejectsZeroDimensions()
    {
        RecordingTarget target = RecordingTarget.Region(0, 0, 0, 100);
        var ex = Assert.Throws<RecordingException>(() =>
            FfmpegRecordingBackend.BuildInputArgs(":99", target, 1920, 1080));
        Assert.Contains("outside the display", ex.Message);
    }

    [Fact]
    public void BuildInputArgsIncludesAlsaAudioWhenRequested()
    {
        RecordingTarget target = RecordingTarget.Fullscreen(1920, 1080).WithAudio("hw:2,0");
        FfmpegRecordingBackend.Input input =
            FfmpegRecordingBackend.BuildInputArgs(":99", target, 1920, 1080);

        Assert.True(input.HasAudio);
        Assert.Contains("-f", input.Arguments);
        Assert.Contains("alsa", input.Arguments);
        Assert.Contains("-i", input.Arguments);
        Assert.Contains("hw:2,0", input.Arguments);
    }

    [Fact]
    public void BuildInputArgsOmitsAudioWhenNotRequested()
    {
        RecordingTarget target = RecordingTarget.Fullscreen(1920, 1080);
        FfmpegRecordingBackend.Input input =
            FfmpegRecordingBackend.BuildInputArgs(":99", target, 1920, 1080);

        Assert.False(input.HasAudio);
        Assert.DoesNotContain("alsa", input.Arguments);
    }

    [Fact]
    public void RecordingTargetWithAudioIsImmutable()
    {
        RecordingTarget original = RecordingTarget.Region(10, 20, 100, 100);
        RecordingTarget withAudio = original.WithAudio("hw:3,0");
        RecordingTarget withoutAudio = withAudio.WithoutAudio();

        Assert.Null(original.AudioDevice);
        Assert.Equal("hw:3,0", withAudio.AudioDevice);
        Assert.Null(withoutAudio.AudioDevice);
        Assert.Equal(RecordingScope.Region, withoutAudio.Scope);
        Assert.Equal(100, withoutAudio.Width);
        Assert.Equal(100, withoutAudio.Height);
    }
}
