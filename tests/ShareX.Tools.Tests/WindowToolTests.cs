using Avalonia;
using Avalonia.Controls;
using ShareX.HelpersLib;
using ShareX.Tools;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace ShareX.Tools.Tests;

public class WindowToolTests
{
    [Fact]
    public void PicksTheBestIconSize()
    {
        static long[] Icon(int size, uint color) => [size, size, .. Enumerable.Repeat((long)color, size * size)];
        using SKBitmap? icon = X11Windows.ReadIcon([.. Icon(8, 0xFFFF0000), .. Icon(48, 0xFF00FF00), .. Icon(32, 0xFF0000FF)], 16);
        Assert.Equal((16, 16), (icon!.Width, icon.Height));
        Assert.Equal(new SKColor(0, 0, 255), icon.GetPixel(8, 8));
        Assert.Null(X11Windows.ReadIcon([], 16));
        Assert.Null(X11Windows.ReadIcon([32, 32, 1], 16)); // truncated
    }

    [Fact]
    public void LeftHandedMappingSwapsButtons()
    {
        Assert.Equal(MouseHighlightButton.Primary, MouseHighlighterMouseHook.Logical(1, [1, 2, 3]));
        Assert.Equal(MouseHighlightButton.Primary, MouseHighlighterMouseHook.Logical(3, [3, 2, 1]));
        Assert.Equal(MouseHighlightButton.Middle, MouseHighlighterMouseHook.Logical(2, []));
        Assert.Null(MouseHighlighterMouseHook.Logical(4, [1, 2, 3, 4]));
    }

    [Fact]
    public void OpaqueUndoesPremultiplication()
    {
        Assert.Equal(0xFF7F3F1Fu, X11Overlay.Opaque(0x80402010));
        Assert.Equal(0u, X11Overlay.Opaque(0));
    }

    private static Window Target(string title, int x, int y) => Ui.Run(() =>
    {
        Window window = new()
        {
            Title = title, Width = 320, Height = 200, Position = new PixelPoint(x, y), WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Avalonia.Media.Brushes.SteelBlue
        };
        window.Show();
        return window;
    });

    [GuiFact]
    public void InspectListsPicksAndChangesWindows()
    {
        Window target = Target("Inspect target", 200, 200), above = Target("Inspect above", 300, 250);
        nint handle = Ui.Handle(target), top = Ui.Handle(above);
        Ui.WaitFor(() => X11.GetWindows().Contains(handle) && X11.GetWindows().Contains(top), "managed windows");
        X11.Use((d, root) => X11.XRaiseWindow(d, top), 0);
        Ui.WaitFor(() => InspectWindowService.GetWindowAtPoint(350, 300, true) == top, "topmost window");
        Assert.Equal(handle, InspectWindowService.GetWindowAtPoint(350, 300, true, [top]));
        Assert.Equal(handle, InspectWindowService.GetWindowAtPoint(220, 300, true));
        Assert.Equal(0, InspectWindowService.GetWindowAtPoint(5, 5, true));

        InspectWindowWindow window = Ui.Run(() => { InspectWindowWindow w = new(); w.Show(); return w; });
        InspectWindowViewModel model = Ui.Run(() => (InspectWindowViewModel)window.DataContext!);
        Assert.Contains("Inspect target", Ui.Run(() => model.Windows.Select(x => x.Title).ToArray()));
        Ui.Run(() => model.SelectedListItem = model.Windows.First(x => x.Title == "Inspect target"));
        string details = Ui.Run(() => model.ClipboardText);
        Assert.Contains(Environment.ProcessId.ToString(), details, StringComparison.Ordinal);
        Ui.Run(() => { model.IsTopMost = true; model.Opacity = 50; });
        Ui.WaitFor(() => new WindowInfo(handle).TopMost, "always on top");
        Assert.InRange(new WindowInfo(handle).Opacity, 127, 128);
        Thread.Sleep(300);
        Ui.Shot("inspect-window");
        Ui.Run(() => model.SelectWindow(0, true));
        Assert.Equal(LinuxStrings.NoTarget, Ui.Run(() => model.SelectedSubtitle));
        Ui.Run(() => { window.Close(); above.Close(); target.Close(); });
    }

    [GuiFact]
    public void BorderlessFillsTheScreenAndRestores()
    {
        Window target = Target("Borderless target", 240, 220);
        nint handle = Ui.Handle(target);
        Ui.WaitFor(() => X11.GetWindows().Contains(handle), "managed window");
        Thread.Sleep(300);
        System.Drawing.Rectangle Client() => X11.Use((d, root) => X11.GetBounds(d, root, handle), default);
        System.Drawing.Rectangle before = Client(), screen = CaptureHelpers.GetScreenBounds();
        WindowStyles style = new WindowInfo(handle).Style;

        Assert.True(BorderlessWindowManager.ToggleBorderlessWindow("borderless TARG"));
        Ui.WaitFor(() => Client() == screen, "borderless size");
        Assert.False(new WindowInfo(handle).Style.HasFlag(WindowStyles.WS_CAPTION));
        Ui.Shot("borderless");
        Assert.True(BorderlessWindowManager.ToggleBorderlessWindow("Borderless target"));
        Ui.WaitFor(() => Client() == before, "restored bounds");
        Assert.Equal(style, new WindowInfo(handle).Style);

        NativeMethods.ShowWindow(handle, (int)WindowShowStyle.ShowMaximized);
        Ui.WaitFor(() => NativeMethods.IsZoomed(handle), "maximized");
        BorderlessWindowManager.ToggleBorderlessWindow(handle);
        Ui.WaitFor(() => Client() == screen, "borderless from maximized");
        BorderlessWindowManager.ToggleBorderlessWindow(handle);
        Ui.WaitFor(() => NativeMethods.IsZoomed(handle), "maximized again");
        Assert.False(BorderlessWindowManager.ToggleBorderlessWindow("no such window"));
        Ui.Run(target.Close);
    }

    [GuiFact]
    public void HighlighterDrawsClicksWithoutBlockingThem()
    {
        int clicks = 0, red = System.Drawing.Color.Red.ToArgb(), lime = System.Drawing.Color.Lime.ToArgb();
        Window target = Target("Click target", 400, 300);
        Ui.Run(() => target.PointerPressed += (_, _) => clicks++);
        Thread.Sleep(500);
        MouseHighlighterOptions options = new()
        {
            Mode = MouseHighlightMode.Circle, PrimaryColor = System.Drawing.Color.Red, SecondaryColor = System.Drawing.Color.Lime, FadeDelay = 0, FadeDuration = 100
        };
        Ui.Run(() => MouseHighlighterManager.SetManualActive(true, options));
        try
        {
            Press(1, true, 500, 400);
            Ui.WaitFor(() => Pixel(500, 400) == red, "highlight");
            Ui.Shot("mouse-highlighter-circle");
            Move(560, 420); // follows the held button
            Ui.WaitFor(() => Pixel(560, 420) == red && Pixel(500, 400) != red, "drag");
            Press(1, false, 560, 420);
            Ui.WaitFor(() => Pixel(560, 420) != red, "fade");
            Assert.Equal(1, clicks);

            Press(3, true, 520, 400);
            Ui.WaitFor(() => Pixel(520, 400) == lime, "secondary color");
            Press(3, false, 520, 400);
            options.FadeDelay = 2000;
            Press(1, true, 520, 400);
            Press(1, false, 520, 400);
            Assert.Equal(red, Pixel(520, 400));
            Press(1, true, 520, 400); // the first highlight is still under the pointer
            Press(1, false, 520, 400);
            Ui.WaitFor(() => clicks == 4, "clicks through the overlay");

            options.Mode = MouseHighlightMode.Ripple;
            Press(1, true, 500, 400);
            Thread.Sleep(400);
            Ui.Shot("mouse-highlighter-ripple");
            Press(1, false, 500, 400);
        }
        finally
        {
            Ui.Run(() => MouseHighlighterManager.SetManualActive(false, options));
            Ui.Run(target.Close);
        }

        using (IDisposable recording = Ui.RunAsync(() => MouseHighlighterManager.BeginRecordingAsync(options)).Result)
            Assert.True(MouseHighlighterManager.IsRecordingActive);
        Assert.False(MouseHighlighterManager.IsRecordingActive);
    }

    private static int Pixel(int x, int y) => CaptureHelpers.GetPixelColor(x, y).ToArgb();
    private static void Move(int x, int y) => X11.Use((d, root) => XTestFakeMotionEvent(d, -1, x, y, 0), 0);
    private static void Press(uint button, bool down, int x, int y)
    {
        Move(x, y);
        X11.Use((d, root) => X11.XTestFakeButtonEvent(d, button, down ? 1 : 0, 0), 0);
        Thread.Sleep(60);
    }

    [DllImport("libXtst.so.6")] private static extern int XTestFakeMotionEvent(nint d, int screen, int x, int y, nuint delay);
}
