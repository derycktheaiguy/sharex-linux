// ShareX Linux: window lookup, icons and borderless mode for Inspect window and Borderless window. GPL-3.0-or-later.
using ShareX.HelpersLib;
using SkiaSharp;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

internal static class X11Windows
{
    /// <summary>The topmost managed window at a screen position, or its deepest child. Zero when there is none.</summary>
    public static nint FromPoint(int x, int y, bool topLevel, IReadOnlyCollection<nint>? ignored = null)
    {
        foreach (nint window in X11.GetWindows())
        {
            if (ignored?.Contains(window) == true || !IsViewable(window) || !NativeMethods.GetWindowRect(window).Contains(x, y)) continue;
            return topLevel ? window : DeepestChild(window, x, y);
        }
        return 0;
    }

    private static bool IsViewable(nint window) => !NativeMethods.IsIconic(window) && X11.Use((d, root) =>
    {
        long[] desktop = X11.GetLongs(d, window, "_NET_WM_DESKTOP"), current = X11.GetLongs(d, root, "_NET_CURRENT_DESKTOP");
        if (desktop.Length > 0 && current.Length > 0 && desktop[0] != current[0] && (uint)desktop[0] != uint.MaxValue) return false;
        return XGetWindowAttributes(d, window, out WindowAttributes attributes) != 0 && attributes.MapState == 2; // IsViewable
    }, false);

    private static nint DeepestChild(nint window, int x, int y) => X11.Use((d, root) =>
    {
        // Most toolkits draw their controls in one window, so this often returns the window itself.
        for (int depth = 0; depth < 32; depth++)
        {
            if (X11.XTranslateCoordinates(d, root, window, x, y, out _, out _, out nint child) == 0 || child == 0) break;
            window = child;
        }
        return window;
    }, window);

    /// <summary>Decodes _NET_WM_ICON, scaled to the 16 pixels that upstream's lists expect.</summary>
    public static SKBitmap? GetIcon(nint window, int size = 16)
    {
        long[] data = X11.Use((d, root) =>
        {
            if (XGetWindowProperty(d, window, X11.Atom(d, "_NET_WM_ICON"), 0, 1 << 20, 0, 6, out _, out int format, out nuint count, out _, out nint pointer) != 0 ||
                pointer == 0) return [];
            try
            {
                long[] values = format == 32 ? new long[(int)count] : [];
                Marshal.Copy(pointer, values, 0, values.Length);
                return values;
            }
            finally { X11.XFree(pointer); }
        }, []);
        return ReadIcon(data, size);
    }

    internal static SKBitmap? ReadIcon(long[] data, int size)
    {
        int best = -1, bestWidth = 0;
        for (int i = 0; i + 2 <= data.Length;)
        {
            long width = data[i], height = data[i + 1];
            if (width is <= 0 or > 1024 || height is <= 0 or > 1024 || i + 2 + width * height > data.Length) break;
            // Prefer the smallest image that does not have to be enlarged.
            if (best < 0 || (bestWidth < size ? width > bestWidth : width >= size && width < bestWidth)) (best, bestWidth) = (i, (int)width);
            i += 2 + (int)(width * height);
        }
        if (best < 0) return null;

        using SKBitmap source = new(new SKImageInfo(bestWidth, (int)data[best + 1], SKColorType.Bgra8888, SKAlphaType.Unpremul));
        int[] pixels = new int[source.Width * source.Height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = unchecked((int)data[best + 2 + i]);
        Marshal.Copy(pixels, 0, source.GetPixels(), pixels.Length);
        source.NotifyPixelsChanged();
        return source.Resize(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    /// <summary>Finds a window by its exact title first, then by part of it.</summary>
    public static nint FindByTitle(string title)
    {
        (nint Handle, string Title)[] windows = X11.GetWindows().Select(x => (x, NativeMethods.GetWindowText(x) ?? "")).ToArray();
        nint exact = windows.FirstOrDefault(x => x.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).Handle;
        return exact != 0 ? exact : windows.FirstOrDefault(x => x.Title.Contains(title, StringComparison.OrdinalIgnoreCase)).Handle;
    }

    public sealed record BorderlessState(Rectangle Client, long[] Hints, bool Maximized);

    public static BorderlessState MakeBorderless(nint window, bool useWorkingArea)
    {
        bool maximized = NativeMethods.IsZoomed(window);
        Rectangle frame = NativeMethods.GetWindowRect(window);
        DesktopScreen screen = DesktopScreen.FromRectangle(frame) ?? throw new InvalidOperationException("No screen contains the window.");
        // Window managers ignore moves of maximized windows.
        if (NativeMethods.IsIconic(window) || maximized) NativeMethods.ShowWindow(window, (int)WindowShowStyle.Restore);
        if (maximized) WaitFor(() => !NativeMethods.IsZoomed(window));

        return X11.Use<BorderlessState?>((d, root) =>
        {
            BorderlessState state = new(X11.GetBounds(d, root, window), X11.GetLongs(d, window, "_MOTIF_WM_HINTS"), maximized);
            X11.SetLongs(d, window, "_MOTIF_WM_HINTS", "_MOTIF_WM_HINTS", 2, 0, 0, 0, 0);
            Rectangle target = useWorkingArea ? screen.WorkingArea : screen.Bounds;
            // Client-side shadows are part of the window and belong outside the screen.
            long[] shadow = X11.GetLongs(d, window, "_GTK_FRAME_EXTENTS");
            if (shadow.Length == 4) target = Rectangle.FromLTRB(target.Left - (int)shadow[0], target.Top - (int)shadow[2],
                target.Right + (int)shadow[1], target.Bottom + (int)shadow[3]);
            MoveClient(d, root, window, target);
            return state;
        }, null) ?? throw new InvalidOperationException("The X server is not available.");
    }

    public static void Restore(nint window, BorderlessState state)
    {
        if (NativeMethods.IsIconic(window)) NativeMethods.ShowWindow(window, (int)WindowShowStyle.Restore);
        X11.Use((d, root) =>
        {
            if (state.Hints.Length > 0) X11.SetLongs(d, window, "_MOTIF_WM_HINTS", "_MOTIF_WM_HINTS", state.Hints);
            else X11.XDeleteProperty(d, window, X11.Atom(d, "_MOTIF_WM_HINTS"));
            MoveClient(d, root, window, state.Client);
            if (state.Maximized) X11.SetState(d, root, window, true, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ");
            return true;
        }, false);
    }

    // Static gravity places the client area itself, whatever decorations the window manager adds around it.
    private static void MoveClient(nint d, nint root, nint window, Rectangle client) =>
        X11.SendToRoot(d, root, window, "_NET_MOVERESIZE_WINDOW", 10 | 0xF00 | 2 << 12, client.X, client.Y, client.Width, client.Height);

    private static void WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 25 && !condition(); i++) Thread.Sleep(20);
    }

    [StructLayout(LayoutKind.Sequential, Size = 136)]
    private struct WindowAttributes
    {
        public int X, Y, Width, Height, BorderWidth, Depth;
        public nint Visual, Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint Colormap;
        public int MapInstalled, MapState;
    }

    [DllImport("libX11.so.6")] private static extern int XGetWindowAttributes(nint display, nint window, out WindowAttributes attributes);
    [DllImport("libX11.so.6")] private static extern int XGetWindowProperty(nint display, nint window, nint property, long offset, long length, int delete,
        nint type, out nint actualType, out int format, out nuint count, out nuint after, out nint data);
}
