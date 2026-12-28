using Avalonia.Controls;
using Avalonia.Threading;
using ShareX.AvaloniaUI.Integration;
using ShareX.HelpersLib;
using ShareX.Tools;
using System.Diagnostics;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ShareX.Tools.Tests;

/// <summary>GUI tests open windows and move the pointer. run-gui-tests.sh sets the variable on an isolated Xvfb.</summary>
public sealed class GuiFactAttribute : FactAttribute
{
    public GuiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SHAREX_TOOLS_GUI_TESTS") != "1") Skip = "Run tests/ShareX.Tools.Tests/run-gui-tests.sh.";
    }
}

public sealed class FFmpegFactAttribute : FactAttribute
{
    public FFmpegFactAttribute() { if (LinuxFFmpeg.Find() == null) Skip = "ffmpeg is not installed."; }
}

internal static class Ui
{
    private static readonly Lazy<bool> Started = new(() =>
    {
        using ManualResetEventSlim ready = new();
        new Thread(() =>
        {
            AvaloniaBootstrapper.EnsureInitialized();
            Dispatcher.UIThread.Post(ready.Set);
            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        }) { IsBackground = true, Name = "UI" }.Start();
        return ready.Wait(20000) ? true : throw new TimeoutException("Avalonia did not start.");
    });

    public static T Run<T>(Func<T> action) { _ = Started.Value; return Dispatcher.UIThread.Invoke(action); }
    public static void Run(Action action) { _ = Started.Value; Dispatcher.UIThread.Invoke(action); }
    public static Task<T> RunAsync<T>(Func<Task<T>> action) { _ = Started.Value; return Dispatcher.UIThread.InvokeAsync(action); }

    public static void WaitFor(Func<bool> condition, string what, int milliseconds = 8000)
    {
        for (Stopwatch time = Stopwatch.StartNew(); !condition(); Thread.Sleep(20))
            if (time.ElapsedMilliseconds > milliseconds) throw new TimeoutException("Timed out: " + what);
    }

    public static nint Handle(Window window) => Run(() => window.TryGetPlatformHandle()!.Handle);

    /// <summary>
    /// Avalonia's GTK dialogs put a fake path in WAYLAND_DISPLAY, which X11.IsWaylandSession then reads as a Wayland session.
    /// Remove this once that property is evaluated only once, at startup.
    /// </summary>
    public static void ForgetGtkWorkaround() => Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);

    /// <summary>Saves the isolated screen when SHAREX_TOOLS_SHOTS names a folder.</summary>
    public static void Shot(string name)
    {
        if (Environment.GetEnvironmentVariable("SHAREX_TOOLS_SHOTS") is not { Length: > 0 } folder) return;
        ForgetGtkWorkaround();
        Directory.CreateDirectory(folder);
        using SkiaSharp.SKBitmap? screen = LinuxScreen.Capture(CaptureHelpers.GetScreenBounds());
        using FileStream file = File.Create(Path.Combine(folder, name + ".png"));
        screen!.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 90);
    }
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("sharex-tools-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, true);

    public string FFmpeg(string name, params string[] arguments)
    {
        string output = File(name);
        using Process process = LinuxFFmpeg.Start(LinuxFFmpeg.Require(), ["-v", "error", "-y", .. arguments, output]);
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }

    /// <summary>Every frame has its own gray level, 5 apart, with B-frames as real encoders write them.</summary>
    public string NumberedVideo(string name = "numbered.mp4", string rate = "25", params string[] extra) => FFmpeg(name,
        ["-f", "lavfi", "-i", $"color=black:s=64x48:r={rate}:d=2,format=gray,geq=lum='N*5'", "-frames:v", "48", "-pix_fmt", "yuv420p",
        "-c:v", "libx264", "-qp", "4", "-bf", "3", "-g", "20", .. extra]);
}
