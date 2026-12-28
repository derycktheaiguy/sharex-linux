using System.Runtime.InteropServices;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

/// <summary>A named RandR monitor and the exact root-pixel bounds shown when it was listed.</summary>
public sealed class X11Monitor
{
    internal X11Monitor(string name, SKRectI bounds, string display, IntPtr root, IntPtr atom, string outputs)
    {
        Name = name;
        Bounds = bounds;
        Display = display;
        Root = root;
        Atom = atom;
        Outputs = outputs;
    }

    public string Name { get; }
    public SKRectI Bounds { get; }
    internal string Display { get; }
    internal IntPtr Root { get; }
    internal IntPtr Atom { get; }
    internal string Outputs { get; }
}

public sealed partial class X11CaptureBackend
{
    private const string MonitorSessionRequired = "Monitor capture requires a local, native X11 session.";
    private const string RandRRequired = "Monitor capture requires XRandR 1.5 or newer and libXrandr.so.2.";
    private const string StaleMonitor = "The selected monitor changed or is no longer available. Open the monitor picker again.";

    public static string? MonitorUnavailableReason => LocalNativeDisplay() is null ? MonitorSessionRequired : null;

    public Task<IReadOnlyList<X11Monitor>> ListMonitorsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => WithRandR<IReadOnlyList<X11Monitor>>(localDisplay =>
        {
            IntPtr display = XOpenDisplay(localDisplay);
            if (display == IntPtr.Zero)
            {
                throw new CaptureUnavailableException("The X11 display could not be opened.");
            }

            try
            {
                if (XQueryExtension(display, "XWAYLAND", out _, out _, out _) != 0)
                {
                    throw new CaptureUnavailableException(MonitorSessionRequired);
                }

                IntPtr root = XDefaultRootWindow(display);
                XGrabServer(display);
                try
                {
                    (int width, int height) = ReadRootSize(display, root);
                    return ReadMonitors(localDisplay, display, root, width, height);
                }
                finally
                {
                    XUngrabServer(display);
                    XFlush(display);
                }
            }
            finally
            {
                XCloseDisplay(display);
            }
        }), cancellationToken);

    internal Task<string> CaptureMonitorAsync(X11Monitor? selection, CancellationToken cancellationToken) =>
        Task.Run(() => WithRandR(localDisplay =>
        {
            // Re-read the monitor layout and pointer under the same server grab as XGetImage.
            using SKBitmap bitmap = CapturePixels(localDisplay, null, null, MaxRootDimension * MaxRootDimension,
                (display, root, width, height) =>
                {
                    IReadOnlyList<X11Monitor> monitors = ReadMonitors(localDisplay, display, root, width, height);
                    if (selection is not null)
                    {
                        return ResolveSelectedMonitor(monitors, selection);
                    }

                    if (XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out _) == 0)
                    {
                        throw new CaptureUnavailableException("The pointer is not on this X11 screen.");
                    }

                    return ResolvePointerMonitor(monitors, x, y);
                });
            cancellationToken.ThrowIfCancellationRequested();
            return StagePng(bitmap);
        }), cancellationToken);

    private static T WithRandR<T>(Func<string, T> action)
    {
        string display = LocalNativeDisplay() ?? throw new CaptureUnavailableException(MonitorSessionRequired);
        try
        {
            return action(display);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new CaptureUnavailableException(RandRRequired);
        }
    }

    internal static SKRectI ResolveSelectedMonitor(IReadOnlyList<X11Monitor> monitors, X11Monitor selected)
    {
        X11Monitor? current = monitors.FirstOrDefault(m => m.Display == selected.Display && m.Root == selected.Root &&
            m.Atom == selected.Atom && m.Name == selected.Name);
        return current is not null && current.Bounds == selected.Bounds && current.Outputs == selected.Outputs
            ? current.Bounds
            : throw new CaptureUnavailableException(StaleMonitor);
    }

    internal static SKRectI ResolvePointerMonitor(IReadOnlyList<X11Monitor> monitors, int x, int y)
    {
        // Mirrored monitors with identical bounds produce the same image; other overlaps are ambiguous.
        SKRectI[] matches = monitors.Select(m => m.Bounds).Where(b => b.Contains(x, y)).Distinct().Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw new CaptureUnavailableException(matches.Length == 0
            ? "The pointer is not over an active X11 monitor."
            : "The pointer is over overlapping monitors. Use the monitor picker to choose one.");
    }

    private static IReadOnlyList<X11Monitor> ReadMonitors(string localDisplay, IntPtr display, IntPtr root, int width, int height)
    {
        if (XRRQueryVersion(display, out int major, out int minor) == 0 || major < 1 || (major == 1 && minor < 5))
        {
            throw new CaptureUnavailableException(RandRRequired);
        }

        IntPtr data = XRRGetMonitors(display, root, 1, out int count);
        try
        {
            if (data == IntPtr.Zero || count <= 0)
            {
                throw new CaptureUnavailableException("XRandR reported no active monitors.");
            }

            var monitors = new List<X11Monitor>(count);
            int size = Marshal.SizeOf<RandRMonitorInfo>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<RandRMonitorInfo>(IntPtr.Add(data, checked(i * size)));
                if (GetMonitorBounds(info.X, info.Y, info.Width, info.Height, width, height) is not { } bounds)
                {
                    continue;
                }

                IntPtr name = XGetAtomName(display, info.Name);
                if (name == IntPtr.Zero)
                {
                    throw new CaptureUnavailableException("XRandR reported an unnamed monitor.");
                }

                try
                {
                    // Compare output XIDs as a set: an order change alone does not change the monitor.
                    var outputs = new IntPtr[info.OutputCount];
                    if (outputs.Length != 0)
                    {
                        Marshal.Copy(info.Outputs, outputs, 0, outputs.Length);
                    }

                    string outputIds = string.Join(",", outputs.Select(id => id.ToInt64()).Order());
                    monitors.Add(new X11Monitor(Marshal.PtrToStringUTF8(name)!, bounds, localDisplay, root, info.Name, outputIds));
                }
                finally
                {
                    XFree(name);
                }
            }

            return monitors.Count > 0 ? monitors
                : throw new CaptureUnavailableException("XRandR reported no active monitors with bounds fully inside the X11 screen.");
        }
        finally
        {
            if (data != IntPtr.Zero)
            {
                XRRFreeMonitors(data);
            }
        }
    }

    internal static SKRectI? GetMonitorBounds(int x, int y, int width, int height, int rootWidth, int rootHeight)
    {
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || (long)x + width > rootWidth || (long)y + height > rootHeight)
        {
            return null;
        }

        return new SKRectI(x, y, x + width, y + height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RandRMonitorInfo
    {
        public IntPtr Name;
        public int Primary, Automatic, OutputCount, X, Y, Width, Height, MillimeterWidth, MillimeterHeight;
        public IntPtr Outputs;
    }

    [DllImport("libXrandr.so.2")]
    private static extern int XRRQueryVersion(IntPtr display, out int major, out int minor);

    [DllImport("libXrandr.so.2")]
    private static extern IntPtr XRRGetMonitors(IntPtr display, IntPtr window, int active, out int count);

    [DllImport("libXrandr.so.2")]
    private static extern void XRRFreeMonitors(IntPtr monitors);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XGetAtomName(IntPtr display, IntPtr atom);

    [DllImport("libX11.so.6")]
    private static extern int XFree(IntPtr data);

    [DllImport("libX11.so.6")]
    private static extern int XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child,
        out int rootX, out int rootY, out int windowX, out int windowY, out uint mask);
}
