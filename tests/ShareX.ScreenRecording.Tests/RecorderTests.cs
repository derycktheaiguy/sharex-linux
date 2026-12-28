using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using ShareX.ScreenRecordingLib;

namespace ShareX.ScreenRecording.Tests;

public class RecorderTests
{
    private static readonly Rectangle Area = new(100, 100, 320, 240);

    private static RecordingOptions Options(string path) => new()
    {
        OutputPath = path, Region = Area, FramesPerSecond = 30, VideoBitrate = 2_000_000,
        CaptureSystemAudio = false, RequireHardwareEncoder = false, IncludeCursor = false
    };

    private static ScreenRecorder Create(RecordingOptions options, List<string> diagnostics)
    {
        ScreenRecorder recorder = new(options);
        recorder.Diagnostic += message => { lock (diagnostics) diagnostics.Add(message); };
        return recorder;
    }

    private static Task<ToolProcess> GstAsync(params string[] arguments) =>
        ToolProcess.StartAsync(ToolProcess.Require("gst-launch-1.0", "The test"), ["-q", .. arguments]);

    private static Task<ToolProcess> ToneAsync() =>
        GstAsync("audiotestsrc", "volume=0.5", "!", "audio/x-raw,rate=48000,channels=2", "!", "pulsesink", "device=test-sink");

    [IsolatedFact]
    public async Task Mp4RegionStopsOnRequest()
    {
        using TestFolder folder = new();
        using ColorWindow window = new(new(100, 100, 160, 240), 0xFF0000), other = new(new(260, 100, 160, 240), 0x00C000);
        List<string> diagnostics = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")), diagnostics);
        await recorder.PrepareAsync();
        Assert.False(recorder.IsRecording);
        await recorder.StartAsync();
        Assert.True(recorder.IsRecording);
        await Task.Delay(1500);
        TimeSpan elapsed = recorder.Elapsed;
        RecordingResult result = await recorder.StopAsync();
        Assert.False(recorder.IsRecording);
        Assert.Equal(["a.mp4"], folder.Entries);
        Assert.Equal("h264,320,240,30/1," + result.VideoFrames, Media.Probe(result.OutputPath, "v", "stream=codec_name,width,height,avg_frame_rate,nb_read_packets"));
        Assert.Equal("", Media.Probe(result.OutputPath, "a", "stream=codec_name"));
        Assert.InRange(result.Duration.TotalSeconds, elapsed.TotalSeconds - 0.1, elapsed.TotalSeconds + 0.4);
        Assert.InRange(Media.Duration(result.OutputPath), result.Duration.TotalSeconds - 0.05, result.Duration.TotalSeconds + 0.05);
        Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 1, new(4, 4, 140, 230)));
        Media.AssertColor(0x00C000, Media.At(result.OutputPath, 1, new(170, 4, 140, 230)));
        Assert.Empty(diagnostics);
    }

    [IsolatedFact]
    public async Task FixedDurationEndsByItself()
    {
        using TestFolder folder = new();
        List<string> diagnostics = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { Duration = TimeSpan.FromSeconds(1.5), FramesPerSecond = 60 }, diagnostics);
        await recorder.StartAsync();
        RecordingResult result = await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(90, result.VideoFrames);
        Assert.Equal(1.5, Media.Duration(result.OutputPath), 2);
        Assert.Empty(diagnostics);
    }

    [IsolatedFact]
    public async Task LowFrameRateStarts()
    {
        using TestFolder folder = new();
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { FramesPerSecond = 1, Duration = TimeSpan.FromSeconds(3) }, []);
        await recorder.StartAsync();
        Assert.Equal(3, (await recorder.Completion).VideoFrames);
    }

    [IsolatedFact]
    public async Task GifReportsProgressAndKeepsTiming()
    {
        using TestFolder folder = new();
        using ColorWindow window = new(Area, 0xFF0000);
        List<int> progress = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.gif")) with { FramesPerSecond = 15, Region = new(100, 100, 201, 151) }, []);
        recorder.EncodingProgressChanged += progress.Add;
        await recorder.StartAsync();
        await Task.Delay(1000);
        window.SetColor(0x0000FF);
        await Task.Delay(1000);
        RecordingResult result = await recorder.StopAsync();
        Assert.Equal(["a.gif"], folder.Entries);
        Assert.Equal("gif,201,151", Media.Probe(result.OutputPath, "v", "stream=codec_name,width,height"));
        Assert.Equal(result.Duration.TotalSeconds, Media.Duration(result.OutputPath), 1);
        Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 0, new(0, 0, 201, 151)), 2);
        byte[] last = Media.Run("ffmpeg", "-v", "error", "-nostdin", "-i", result.OutputPath, "-vf", "reverse", "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
        Assert.Equal<byte>([0, 0, 255], last[..3]);
        Assert.Equal(0, progress[0]);
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.Order(), progress);
    }

    [IsolatedFact]
    public async Task PauseIsCutOutAndResumeMovesTheRegion()
    {
        using TestFolder folder = new();
        using ColorWindow first = new(Area, 0xFF0000), second = new(new(600, 300, 320, 240), 0x0000FF);
        List<string> diagnostics = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")), diagnostics);
        await recorder.StartAsync();
        await Task.Delay(1000);
        recorder.Pause();
        Assert.True(recorder.IsPaused);
        TimeSpan paused = recorder.Elapsed;
        await Task.Delay(1500);
        Assert.Equal(paused, recorder.Elapsed);
        Assert.Throws<ArgumentException>(() => recorder.Resume(new Rectangle(0, 0, 100, 100)));
        recorder.Resume(new Rectangle(600, 300, 320, 240));
        await WaitFor(() => !recorder.IsPaused);
        await Task.Delay(1000);
        RecordingResult result = await recorder.StopAsync();
        Assert.InRange(result.Duration.TotalSeconds, 1.8, 2.8);
        Assert.InRange(Media.Duration(result.OutputPath), result.Duration.TotalSeconds - 0.05, result.Duration.TotalSeconds + 0.05);
        Assert.Equal(result.VideoFrames.ToString(), Media.Probe(result.OutputPath, "v", "stream=nb_read_packets"));
        Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 0.5, new(4, 4, 300, 230)));
        Media.AssertColor(0x0000FF, Media.At(result.OutputPath, result.Duration.TotalSeconds - 0.3, new(4, 4, 300, 230)));
        Assert.Equal(["a.mp4"], folder.Entries);
        Assert.Empty(diagnostics);
    }

    [IsolatedFact]
    public async Task StopWhilePausedKeepsTheRecording()
    {
        using TestFolder folder = new();
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")), []);
        await recorder.StartAsync();
        await Task.Delay(700);
        recorder.Pause();
        recorder.Resume();
        recorder.Pause();
        await Task.Delay(700);
        RecordingResult result = await recorder.StopAsync();
        Assert.InRange(result.Duration.TotalSeconds, 0.5, 1.3);
    }

    [IsolatedFact]
    public async Task AbortLeavesNothingBehind()
    {
        using TestFolder folder = new();
        foreach (string name in new[] { "a.mp4", "a.gif" })
        {
            ScreenRecorder recorder = Create(Options(folder.File(name)), []);
            await recorder.StartAsync();
            await Task.Delay(500);
            recorder.RequestAbort();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorder.Completion);
            await recorder.DisposeAsync();
            Assert.Empty(folder.Entries);
        }
        // Aborting from the first progress report cancels GIF encoding.
        await using ScreenRecorder gif = Create(Options(folder.File("b.gif")), []);
        gif.EncodingProgressChanged += _ => gif.RequestAbort();
        await gif.StartAsync();
        await Task.Delay(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(gif.StopAsync);
        Assert.Empty(folder.Entries);
    }

    [IsolatedFact]
    public async Task StopBeforeStartIsCanceled()
    {
        using TestFolder folder = new();
        ScreenRecorder recorder = Create(Options(folder.File("a.mp4")), []);
        await recorder.PrepareAsync();
        recorder.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorder.Completion);
        Assert.Empty(folder.Entries);
        recorder.RequestStop();
    }

    [IsolatedFact]
    public async Task ExistingFilesAreNeverReplaced()
    {
        using TestFolder folder = new();
        File.WriteAllText(folder.File("a.mp4"), "keep");
        await using (ScreenRecorder recorder = Create(Options(folder.File("a.mp4")), []))
            await Assert.ThrowsAsync<IOException>(() => recorder.PrepareAsync());
        Assert.Equal("keep", File.ReadAllText(folder.File("a.mp4")));

        // Another program can also take the name while recording.
        await using ScreenRecorder late = Create(Options(folder.File("b.mp4")), []);
        await late.StartAsync();
        File.WriteAllText(folder.File("b.mp4"), "other");
        await Assert.ThrowsAsync<IOException>(late.StopAsync);
        Assert.Equal("other", File.ReadAllText(folder.File("b.mp4")));
        Assert.Equal(["a.mp4", "b.mp4"], folder.Entries);
    }

    [IsolatedFact]
    public async Task RegionOutsideTheDesktopIsRejected()
    {
        using TestFolder folder = new();
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { Region = new(1200, 0, 320, 240) }, []);
        await Assert.ThrowsAsync<ArgumentException>(() => recorder.PrepareAsync());
        Assert.Empty(folder.Entries);
    }

    [IsolatedFact]
    public async Task WindowIncludesItsFrameAndClosingItKeepsTheRecording()
    {
        using TestFolder folder = new();
        using ColorWindow window = new(new(300, 200, 321, 241), 0x00C000, managed: true);
        List<string> diagnostics = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { WindowHandle = window.Id, Region = default }, diagnostics);
        await recorder.StartAsync();
        Assert.Throws<InvalidOperationException>(() => recorder.Resume(Area));
        await Task.Delay(1000);
        window.Close();
        RecordingResult result = await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        string[] size = Media.Probe(result.OutputPath, "v", "stream=width,height").Split(',');
        // The window manager's frame includes a title bar.
        Assert.InRange(int.Parse(size[0]), 320, 340);
        Assert.InRange(int.Parse(size[1]), 250, 290);
        Media.AssertColor(0x00C000, Media.At(result.OutputPath, 0.5, new(20, 60, 200, 150)));
        Assert.Single(diagnostics);
    }

    [IsolatedFact]
    public async Task CursorIsOptional()
    {
        using TestFolder folder = new();
        using ColorWindow window = new(Area, 0x808080);
        window.MovePointer(200, 200);
        foreach (bool cursor in new[] { true, false })
        {
            await using ScreenRecorder recorder = Create(Options(folder.File(cursor + ".mp4")) with { IncludeCursor = cursor, Duration = TimeSpan.FromSeconds(0.5) }, []);
            await recorder.StartAsync();
            Color pointer = Media.At((await recorder.Completion).OutputPath, 0.2, new(90, 90, 24, 24));
            Assert.Equal(cursor, Math.Abs(pointer.R - 0x80) > 4);
        }
    }

    [IsolatedFact]
    public async Task HardwareIsPreferredWithASoftwareFallback()
    {
        using TestFolder folder = new();
        using ColorWindow window = new(Area, 0xFF0000);
        List<string> diagnostics = [];
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { RequireHardwareEncoder = true }, diagnostics);
        await recorder.StartAsync();
        await Task.Delay(500);
        recorder.Pause();
        await Task.Delay(300);
        recorder.Resume();
        await WaitFor(() => !recorder.IsPaused);
        await Task.Delay(500);
        RecordingResult result = await recorder.StopAsync();
        Console.WriteLine("Encoder: " + result.Encoder);
        Assert.Equal(result.Encoder.IsHardwareAccelerated, diagnostics.Count == 0);
        Assert.Equal(result.VideoFrames.ToString(), Media.Probe(result.OutputPath, "v", "stream=nb_read_packets"));
        Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 0.7, new(4, 4, 300, 230)));

        // No hardware encoder accepts a video this small.
        diagnostics.Clear();
        await using ScreenRecorder tiny = Create(Options(folder.File("b.mp4")) with { RequireHardwareEncoder = true, Region = new(100, 100, 16, 16), Duration = TimeSpan.FromSeconds(0.5) }, diagnostics);
        await tiny.StartAsync();
        Assert.False((await tiny.Completion).Encoder.IsHardwareAccelerated);
        Assert.Single(diagnostics);
    }

    [IsolatedFact]
    public async Task SystemAudioAndMicrophoneAreMixed()
    {
        using TestFolder folder = new();
        Assert.Contains(new AudioCaptureDevice("test-sink", "Test Sink"), AudioCaptureDevices.GetSystemAudioDevices());
        Assert.Contains(new AudioCaptureDevice("test-mic", "Test Mic"), AudioCaptureDevices.GetMicrophones());
        await using ToolProcess tone = await ToneAsync();
        await Task.Delay(1000);
        async Task<double> VolumeAsync(string name, float gain, bool microphone)
        {
            await using ScreenRecorder recorder = Create(Options(folder.File(name)) with
            {
                CaptureSystemAudio = true, SystemAudioDeviceId = "test-sink", SystemAudioGain = gain, CaptureMicrophone = microphone, MicrophoneDeviceId = "test-mic"
            }, []);
            await recorder.StartAsync();
            await Task.Delay(800);
            recorder.Pause();
            await Task.Delay(300);
            recorder.Resume();
            await WaitFor(() => !recorder.IsPaused);
            await Task.Delay(800);
            RecordingResult result = await recorder.StopAsync();
            Assert.Equal("aac,48000,2", Media.Probe(result.OutputPath, "a", "stream=codec_name,sample_rate,channels"));
            double Length(string stream) => double.Parse(Media.Probe(result.OutputPath, stream, "stream=duration"), CultureInfo.InvariantCulture);
            Assert.InRange(Length("a"), Length("v") - 0.05, Length("v") + 0.05);
            return Media.Volume(result.OutputPath);
        }
        double full = await VolumeAsync("a.mp4", 1, false), quiet = await VolumeAsync("b.mp4", 0.25f, true);
        Assert.InRange(full, -14, -7);
        Assert.InRange(full - quiet, 9, 15);
    }

    [IsolatedFact]
    public async Task SoundStaysInSyncWithThePicture()
    {
        using TestFolder folder = new();
        // Each second starts with 0.2 s of white picture and a beep.
        Media.Run("ffmpeg", "-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=black:s=320x240:r=50:d=12,geq=lum='if(lt(mod(T,1),0.2),235,16)':cb=128:cr=128",
            "-f", "lavfi", "-i", "aevalsrc='if(lt(mod(t,1),0.2),0.8*sin(2*PI*1000*t),0)':s=48000:d=12", "-c:v", "libx264", "-c:a", "pcm_s16le", folder.File("clip.mkv"));
        await using ToolProcess player = await GstAsync("filesrc", "location=" + folder.File("clip.mkv"), "!", "matroskademux", "name=d",
            "d.video_0", "!", "queue", "!", "h264parse", "!", "avdec_h264", "!", "videoconvert", "!", "ximagesink",
            "d.audio_0", "!", "queue", "!", "audioconvert", "!", "pulsesink", "device=test-sink");
        await Task.Delay(2000);
        RecordingOptions options = Options(folder.File("a.mp4")) with { Region = new(0, 0, 1280, 720), CaptureSystemAudio = true, SystemAudioDeviceId = "test-sink" };
        await using ScreenRecorder recorder = Create(options, []);
        await recorder.StartAsync();
        await Task.Delay(1500);
        recorder.Pause();
        await Task.Delay(400);
        recorder.Resume();
        await WaitFor(() => !recorder.IsPaused);
        await Task.Delay(2500);
        RecordingResult result = await recorder.StopAsync();
        double[] flashes = Media.Times(result.OutputPath, "-vf", "blackdetect=d=0.3:pix_th=0.1:pic_th=0.95", "black_end");
        double[] beeps = Media.Times(result.OutputPath, "-af", "silencedetect=n=-40dB:d=0.3", "silence_end");
        Console.WriteLine($"Flashes: {string.Join(' ', flashes)}. Beeps: {string.Join(' ', beeps)}");
        double[] offsets = flashes.Where(time => time < result.Duration.TotalSeconds - 0.1)
            .Select(flash => beeps.Select(beep => beep - flash).MinBy(Math.Abs)).ToArray();
        Assert.True(offsets.Length >= 2);
        Assert.All(offsets, offset => Assert.InRange(offset, -0.15, 0.15));
    }

    [IsolatedFact]
    public async Task MissingAudioDeviceFailsWithoutOutput()
    {
        using TestFolder folder = new();
        await using ScreenRecorder recorder = Create(Options(folder.File("a.mp4")) with { CaptureMicrophone = true, MicrophoneDeviceId = "does-not-exist" }, []);
        IOException error = await Assert.ThrowsAsync<IOException>(() => recorder.StartAsync());
        Assert.Contains("Audio", error.Message);
        await Assert.ThrowsAsync<IOException>(() => recorder.Completion);
        Assert.Empty(folder.Entries);
    }

    // The mock stream shares desktop pixels 100,50 to 740,530. Its left half is red and its right half is blue.
    [IsolatedFact]
    public async Task WaylandRecordsTheRegionThroughThePortal()
    {
        using TestFolder folder = new();
        await using ToolProcess tone = await ToneAsync();
        await Task.Delay(500);
        Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "wayland");
        try
        {
            List<string> diagnostics = [];
            RecordingOptions options = Options(folder.File("a.mp4")) with { Region = new(320, 100, 200, 120), CaptureSystemAudio = true, SystemAudioDeviceId = "test-sink" };
            await using (ScreenRecorder recorder = Create(options, diagnostics))
            {
                await recorder.StartAsync();
                await Task.Delay(1500);
                recorder.Pause();
                await Task.Delay(300);
                recorder.Resume(new Rectangle(500, 100, 200, 120));
                await WaitFor(() => !recorder.IsPaused);
                await Task.Delay(1000);
                RecordingResult result = await recorder.StopAsync();
                Assert.InRange(result.Duration.TotalSeconds, 2.2, 3.5);
                Assert.Equal("h264,200,120,30/1", Media.Probe(result.OutputPath, "v", "stream=codec_name,width,height,avg_frame_rate"));
                Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 1, new(4, 4, 90, 110)));
                Media.AssertColor(0x0000FF, Media.At(result.OutputPath, 1, new(106, 4, 90, 110)));
                Media.AssertColor(0x0000FF, Media.At(result.OutputPath, result.Duration.TotalSeconds - 0.3, new(4, 4, 190, 110)));
                Assert.InRange(Media.Volume(result.OutputPath), -16, -7);
            }
            Assert.Empty(diagnostics);

            // The second recording reuses the approval. It ends when the user stops sharing.
            await using ScreenRecorder gif = Create(options with { OutputPath = folder.File("b.gif"), FramesPerSecond = 15, IncludeCursor = true }, diagnostics);
            await gif.StartAsync();
            await Task.Delay(800);
            Media.Run("gdbus", "call", "--session", "--dest", "org.freedesktop.portal.Desktop", "--object-path", "/org/freedesktop/portal/desktop", "--method", "org.sharex.Test.EndSharing");
            RecordingResult ended = await gif.Completion.WaitAsync(TimeSpan.FromSeconds(20));
            Media.AssertColor(0xFF0000, Media.At(ended.OutputPath, 0, new(4, 4, 90, 110)), 4);
            Assert.Single(diagnostics);

            // The left 100 pixels are outside the shared monitor, so they are black.
            diagnostics.Clear();
            await using (ScreenRecorder partial = Create(options with { OutputPath = folder.File("c.mp4"), Region = new(0, 60, 200, 120), Duration = TimeSpan.FromSeconds(1) }, diagnostics))
            {
                await partial.StartAsync();
                RecordingResult result = await partial.Completion.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal(1.0, Media.Duration(result.OutputPath), 1);
                Media.AssertColor(0x000000, Media.At(result.OutputPath, 0.5, new(4, 4, 90, 110)));
                Media.AssertColor(0xFF0000, Media.At(result.OutputPath, 0.5, new(106, 4, 90, 110)));
            }
            Assert.Single(diagnostics);
            string log = File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("SHAREX_TEST_WORK")!, "portal.log"));
            Assert.Contains("\"cursor_mode\": 1", log);
            Assert.Contains("\"cursor_mode\": 2", log);
            Assert.Contains("\"restore_token\": \"token1\"", log);
            Assert.Equal(["a.mp4", "b.gif", "c.mp4"], folder.Entries);
        }
        finally { Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11"); }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        Stopwatch time = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(15), "Timed out.");
            await Task.Delay(20);
        }
    }
}
