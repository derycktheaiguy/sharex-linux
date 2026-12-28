// ShareX Linux: X11 geometry for the recorder. GPL-3.0-or-later.
using ShareX.HelpersLib;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.ScreenRecordingLib;

/// <summary>What x11grab reads. Window is zero for the root window, and Area is relative to it.</summary>
internal sealed record X11Target(nint Window, Rectangle Area);

internal static class X11Capture
{
    public static X11Target GetTarget(RecordingOptions options, Rectangle region)
    {
        if (options.WindowHandle != 0) return GetWindowTarget(options.WindowHandle);
        Rectangle screen = X11.Use((d, root) => X11.GetBounds(d, root, root), Rectangle.Empty);
        if (screen.IsEmpty) throw new IOException("The X11 display could not be opened.");
        if (!screen.Contains(region))
            throw new ArgumentException($"The recording region {Describe(region)} is outside the {screen.Width}x{screen.Height} desktop.");
        return new(0, region);
    }

    private static X11Target GetWindowTarget(nint window)
    {
        X11Target? target = X11.Use<X11Target?>((d, root) =>
        {
            Rectangle client = X11.GetBounds(d, root, window);
            if (client.IsEmpty) return null;
            // Record the window manager's frame, which holds the title bar of server-side decorated windows.
            nint frame = window;
            while (XQueryTree(d, frame, out _, out nint parent, out nint children, out _) != 0)
            {
                if (children != 0) X11.XFree(children);
                if (parent == 0 || parent == root) break;
                frame = parent;
            }
            if (!IsViewable(d, frame) || !IsViewable(d, window)) return null;
            Rectangle outer = X11.GetBounds(d, root, frame);
            Rectangle visible = Rectangle.Intersect(X11.GetFrameBounds(d, root, window), outer);
            if (visible.IsEmpty) visible = outer;
            visible.Offset(-outer.X, -outer.Y);
            return new X11Target(frame, visible);
        }, null);
        return target ?? throw new IOException("The window cannot be recorded. It may be closed, minimized or on another workspace.");
    }

    /// <summary>Current window rectangle in desktop coordinates, limited to the desktop.</summary>
    public static Rectangle GetWindowBounds(nint window) => X11.Use((d, root) =>
        Rectangle.Intersect(X11.GetFrameBounds(d, root, window), X11.GetBounds(d, root, root)), Rectangle.Empty);

    public static IReadOnlyList<Rectangle> GetMonitors() => X11.Use<IReadOnlyList<Rectangle>>((d, root) =>
    {
        List<Rectangle> result = [];
        try
        {
            nint monitors = XRRGetMonitors(d, root, 1, out int count);
            if (monitors == 0) return result;
            int size = Marshal.SizeOf<MonitorInfo>();
            for (int i = 0; i < count; i++)
            {
                MonitorInfo info = Marshal.PtrToStructure<MonitorInfo>(monitors + i * size);
                result.Add(new(info.X, info.Y, info.Width, info.Height));
            }
            XRRFreeMonitors(monitors);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return result;
    }, []);

    public static string Describe(Rectangle r) => $"{r.Width}x{r.Height} at {r.X},{r.Y}";

    private static bool IsViewable(nint d, nint window) => XGetWindowAttributes(d, window, out WindowAttributes attributes) != 0 && attributes.MapState == 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public nint Name; public int Primary, Automatic, OutputCount, X, Y, Width, Height, WidthMm, HeightMm; public nint Outputs;
    }

    // XWindowAttributes on LP64 is 136 bytes with map_state at offset 92.
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    private struct WindowAttributes { [FieldOffset(92)] public int MapState; }

    [DllImport("libX11.so.6")] private static extern int XGetWindowAttributes(nint d, nint window, out WindowAttributes attributes);
    [DllImport("libX11.so.6")] private static extern int XQueryTree(nint d, nint window, out nint root, out nint parent, out nint children, out uint count);
    [DllImport("libXrandr.so.2")] private static extern nint XRRGetMonitors(nint d, nint window, int active, out int count);
    [DllImport("libXrandr.so.2")] private static extern void XRRFreeMonitors(nint monitors);
}
