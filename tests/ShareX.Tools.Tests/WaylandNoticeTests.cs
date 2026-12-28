using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ShareX.Tools;

namespace ShareX.Tools.Tests;

public sealed class WaylandFactAttribute : FactAttribute
{
    public WaylandFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SHAREX_TOOLS_GUI_TESTS") != "1" || !LinuxStrings.ShowWaylandNotice)
            Skip = "Run TOOLS_TEST_SESSION=wayland run-gui-tests.sh --filter WaylandNoticeTests.";
    }
}

public class WaylandNoticeTests
{
    [WaylandFact]
    public void WindowToolsExplainTheirLimits()
    {
        AssertShows(() => new InspectWindowWindow(), LinuxStrings.WaylandWindows);
        AssertShows(() => new BorderlessWindowWindow(), LinuxStrings.WaylandWindows);
        AssertShows(() => new MouseHighlighterWindow(new(), null), LinuxStrings.HighlighterOnWayland);
    }

    [WaylandFact]
    public void HighlighterRefusesButDoesNotStopRecordings()
    {
        Assert.Throws<PlatformNotSupportedException>(() => Ui.Run(() => MouseHighlighterManager.SetManualActive(true, new())));
        Assert.False(MouseHighlighterManager.IsManuallyActive);
        using IDisposable recording = Ui.RunAsync(() => MouseHighlighterManager.BeginRecordingAsync(new())).Result;
        Assert.False(MouseHighlighterManager.IsRecordingActive);
    }

    private static void AssertShows(Func<Window> create, string text)
    {
        Window window = Ui.Run(() => { Window w = create(); w.Show(); return w; });
        Thread.Sleep(400);
        Ui.Run(() =>
        {
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == text && x.IsEffectivelyVisible && x.Bounds.Height > 0);
            if (Environment.GetEnvironmentVariable("SHAREX_TOOLS_SHOTS") is { Length: > 0 } folder)
            {
                using RenderTargetBitmap image = new(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
                image.Render(window);
                image.Save(Path.Combine(folder, "wayland-" + window.GetType().Name + ".png"));
            }
            window.Close();
        });
    }
}
