using ShareX.Tools;
using System.Globalization;

namespace ShareX.Tools.Tests;

public class VideoTests
{
    [Fact]
    public void ReadsStreamDetails()
    {
        LinuxVideoInfo info = LinuxFFmpeg.Parse("""
              Duration: 00:01:02.50, start: 0.000000, bitrate: 812 kb/s
              Stream #0:0[0x1](und): Video: h264 (High) (avc1 / 0x31637661), yuv420p(tv, bt709), 1440x1080 [SAR 4:3 DAR 16:9], 700 kb/s, 29.97 fps, 29.97 tbr, 30k tbn (default)
              Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, stereo, fltp, 128 kb/s (default)
            """, 62.5);
        Assert.Equal((1920, 1080, true, 812, "h264", "aac"), (info.Width, info.Height, info.HasAudio, info.Bitrate, info.VideoCodec, info.AudioCodec));
        Assert.Equal(30000 / 1001d, info.FrameRate, 6);
    }

    [Fact]
    public void AppliesRotationAndIgnoresCoverArt()
    {
        LinuxVideoInfo info = LinuxFFmpeg.Parse("""
              Stream #0:0: Video: mjpeg, yuvj420p, 500x500, 90k tbr, 90k tbn (attached pic)
              Stream #0:1: Video: hevc (Main), yuv420p, 1920x1080, 7.5 fps, 60 tbr, 600 tbn (default)
                  Side data:
                    displaymatrix: rotation of -90.00 degrees
            """, 1);
        Assert.Equal((1080, 1920, 60d, false), (info.Width, info.Height, info.FrameRate, info.HasAudio));
    }

    [FFmpegFact]
    public async Task EverySeekShowsTheRequestedFrame()
    {
        using TempFolder folder = new();
        foreach (string rate in new[] { "25", "30000/1001" })
        {
            string path = folder.NumberedVideo(rate.Replace('/', '_') + ".mp4", rate);
            LinuxVideoInfo info = await LinuxFFmpeg.ProbeAsync(path);
            for (int frame = 0; frame < 48; frame++)
            {
                var image = await LinuxVideoReader.ReadStillAsync(path, info, frame / info.FrameRate, default);
                Assert.Equal(frame, FrameNumber(image!.Value.Pixels));
            }
            // The very end shows the last frame rather than nothing.
            Assert.Equal(47, FrameNumber((await LinuxVideoReader.ReadStillAsync(path, info, info.Duration, default))!.Value.Pixels));
        }
    }

    [FFmpegFact]
    public async Task FindsTheDurationOfStreamedFilesAndOddNames()
    {
        using TempFolder folder = new();
        string path = folder.NumberedVideo("-a: b%d #1.mkv", "25", "-f", "matroska", "-live", "1");
        LinuxVideoInfo info = await LinuxFFmpeg.ProbeAsync(path);
        Assert.InRange(info.Duration, 1.8, 2);
        Assert.NotNull(await LinuxVideoReader.ReadStillAsync(path, info, 1, default));
    }

    [FFmpegFact]
    public async Task ReportsFilesThatAreNotVideos()
    {
        using TempFolder folder = new();
        File.WriteAllText(folder.File("x.mp4"), "no video");
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinuxFFmpeg.ProbeAsync(folder.File("x.mp4")));
    }

    [FFmpegFact]
    public async Task TrimsAndTakesThumbnails()
    {
        using TempFolder folder = new();
        string path = folder.FFmpeg("in.mp4", "-f", "lavfi", "-i", "testsrc=s=320x240:r=25:d=6", "-pix_fmt", "yuv420p");
        // The settings may still hold a Windows default.
        await new VideoTrimmerService("ffmpeg.exe").TrimAsync(path, folder.File("out.mp4"), 1, 3, 6, true, new Progress<double>(), default);
        Assert.InRange((await LinuxFFmpeg.ProbeAsync(folder.File("out.mp4"))).Duration, 1.9, 2.1);

        VideoThumbnailOptions options = new() { OutputLocation = ThumbnailLocationType.CustomFolder, CustomOutputDirectory = folder.File("thumbs"), OpenDirectory = false, ThumbnailCount = 3 };
        List<VideoThumbnailInfo> result = await Task.Run(() => new VideoThumbnailer("ffmpeg.exe", options).TakeThumbnails(path));
        Assert.All(result, x => Assert.True(new FileInfo(x.FilePath).Length > 0));
        Assert.NotEmpty(result);
    }

    [Fact]
    public void VolumeScalesSamples()
    {
        short[] samples = [short.MinValue, -100, 0, short.MaxValue];
        LinuxAudioPlayer.Scale(samples, 0.5f);
        Assert.Equal([-16384, -50, 0, 16383], samples);
    }

    /// <summary>BGRA gray back to the frame number: limited range luma was written directly from full range gray.</summary>
    private static int FrameNumber(byte[] pixels) => (int)Math.Round(pixels[(24 * 64 + 32) * 4 + 1] / 5d);

    [GuiFact]
    public async Task PlayerPlaysSeeksAndSteps()
    {
        using TempFolder folder = new();
        string path = folder.FFmpeg("play.mp4", "-f", "lavfi", "-i", "testsrc=s=640x360:r=25:d=3", "-f", "lavfi", "-i", "sine=d=3",
            "-pix_fmt", "yuv420p", "-c:a", "aac");
        VideoPlayerWindow window = Ui.Run(() => { VideoPlayerWindow w = new(path); w.Show(); return w; });
        VideoPlayerViewModel model = Ui.Run(() => (VideoPlayerViewModel)window.DataContext!);
        Ui.WaitFor(() => Ui.Run(() => model.IsPlaying), "playback");
        System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
        Ui.WaitFor(() => Ui.Run(() => model.Position) > 1, "progress");
        Ui.Shot("video-player");
        Ui.WaitFor(() => Ui.Run(() => !model.IsPlaying), "end");
        Assert.InRange(time.Elapsed.TotalSeconds, 2, 4.5);
        Assert.Equal(3, Ui.Run(() => model.Position), 1);

        Ui.Run(() => model.Position = 1);
        Ui.Run(() => model.StepForwardCommand.Execute(null));
        Assert.Equal(1.04, Ui.Run(() => model.Position), 3);
        Ui.Run(() => model.StepBackwardCommand.Execute(null));
        Assert.Equal(1, Ui.Run(() => model.Position), 3);
        Ui.Run(model.TogglePlay);
        Ui.WaitFor(() => Ui.Run(() => model.IsPlaying), "resume");
        Ui.Run(model.TogglePlay);
        Assert.False(Ui.Run(() => model.IsPlaying));
        await Task.Delay(300);
        Assert.InRange(Ui.Run(() => model.Position), 1, 1.5);
        Ui.Run(window.Close);
    }

    [GuiFact]
    public async Task PlayerExplainsFailures()
    {
        using TempFolder folder = new();
        File.WriteAllText(folder.File("bad.mp4"), "no video");
        VideoPlayerWindow window = Ui.Run(() => { VideoPlayerWindow w = new(); w.Show(); return w; });
        VideoPlayerViewModel model = Ui.Run(() => (VideoPlayerViewModel)window.DataContext!);
        await Ui.RunAsync(async () => { await model.LoadInputAsync(folder.File("bad.mp4")); return 0; });
        Assert.DoesNotContain("Windows", Ui.Run(() => model.StatusText), StringComparison.Ordinal);
        Assert.False(Ui.Run(() => model.HasVideo));
        Ui.Run(window.Close);
    }

    [GuiFact]
    public void TrimmerShowsPreviewAndFilmstripAndStopsAtTheEnd()
    {
        using TempFolder folder = new();
        string path = folder.FFmpeg("trim.mp4", "-f", "lavfi", "-i", "testsrc=s=640x360:r=25:d=4", "-pix_fmt", "yuv420p");
        VideoTrimmerWindow window = Ui.Run(() => { VideoTrimmerWindow w = new("ffmpeg.exe", path); w.Show(); return w; });
        VideoTrimmerViewModel model = Ui.Run(() => (VideoTrimmerViewModel)window.DataContext!);
        Ui.WaitFor(() => Ui.Run(() => model.Thumbnails.Count) == 12, "filmstrip");
        Ui.Run(() => { model.Start = 1; model.End = 2; model.Position = 1; });
        Thread.Sleep(500);
        Ui.Shot("video-trimmer");
        Ui.Run(() => model.TogglePlayCommand.Execute(null));
        Ui.WaitFor(() => Ui.Run(() => model.IsPlaying), "playback");
        Ui.WaitFor(() => Ui.Run(() => !model.IsPlaying), "stop at selection end");
        Assert.Equal(2, Ui.Run(() => model.Position), 3);
        Ui.Run(window.Close);
    }
}
