using ShareX.Tools;
using System.Diagnostics;

namespace ShareX.Tools.Tests;

public sealed class SoundFactAttribute : FactAttribute
{
    public SoundFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SHAREX_TOOLS_SOUND_TESTS") != "1") Skip = "Plays a tone. Set SHAREX_TOOLS_SOUND_TESTS=1 and an isolated PULSE_SERVER.";
    }
}

public class AudioTests
{
    [SoundFact]
    public void ClockFollowsTheSpeakers()
    {
        using TempFolder folder = new();
        string path = folder.FFmpeg("tone.mp4", "-f", "lavfi", "-i", "color=s=64x64:d=3", "-f", "lavfi", "-i", "sine=f=1000:d=3",
            "-pix_fmt", "yuv420p", "-c:a", "aac");
        using LinuxAudioPlayer player = new(path, 1);
        Assert.Equal(0, player.Elapsed);
        player.Start();
        Ui.WaitFor(() => player.Elapsed > 0.2, "sound");
        Stopwatch time = Stopwatch.StartNew();
        double start = player.Elapsed, previous = start;
        while (time.Elapsed.TotalSeconds < 1)
        {
            double now = player.Elapsed;
            Assert.True(now >= previous - 0.001, "the clock went backwards");
            previous = now;
            Thread.Sleep(5);
        }
        Assert.InRange(player.Elapsed - start, 0.85, 1.15);
        Ui.WaitFor(() => player.Finished, "end");
        Assert.Null(player.Error);
        Assert.InRange(player.Elapsed, 1.8, 2.4);
    }
}
