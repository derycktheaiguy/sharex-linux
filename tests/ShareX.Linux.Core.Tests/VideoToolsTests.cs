using System.Diagnostics;
using ShareX.Linux.Core.Tools;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class VideoToolsTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("sharex-video-tools-");

    [Fact]
    public void VideoToolsOperateOnSyntheticClip()
    {
        if (!VideoTools.IsAvailable)
        {
            return; // ffmpeg is not on PATH in this environment.
        }

        string source = Path.Combine(_temp.FullName, "clip.mp4");
        CreateClip(source);

        string thumb = Path.Combine(_temp.FullName, "thumb.png");
        VideoTools.ExtractThumbnail(source, thumb);
        Assert.True(File.Exists(thumb));
        using (SKBitmap bitmap = SKBitmap.Decode(thumb))
        {
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
        }

        string trimmed = Path.Combine(_temp.FullName, "trimmed.mp4");
        VideoTools.TrimVideo(source, trimmed, 0.5, 0.5);
        Assert.True(new FileInfo(trimmed).Length > 0);

        string converted = Path.Combine(_temp.FullName, "converted.mp4");
        VideoTools.ConvertVideo(source, converted);
        Assert.True(new FileInfo(converted).Length > 0);

        string gif = Path.Combine(_temp.FullName, "clip.gif");
        VideoTools.CreateGif(source, gif, fps: 5, width: 80);
        byte[] header = File.ReadAllBytes(gif).Take(3).ToArray();
        Assert.Equal("GIF", System.Text.Encoding.ASCII.GetString(header));
    }

    [Fact]
    public void CreateGifRejectsBadArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VideoTools.CreateGif("missing.mp4", "out.gif", fps: 0));
    }

    private static void CreateClip(string path)
    {
        string ffmpeg = VideoTools.FfmpegPath!;
        var start = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi",
                     "-i", "testsrc=size=160x120:rate=10", "-t", "1.5", "-pix_fmt", "yuv420p", path })
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "ffmpeg could not create the test clip: " + error);
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
