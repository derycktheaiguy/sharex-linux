using System.Runtime.InteropServices;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

/// <summary>A top-level X11 client window and its root-relative bounds.</summary>
public sealed record X11Window(string Title, SKRectI Bounds);

public sealed partial class X11CaptureBackend
{
    private const int MaxWindowCount = 512;

    public static string? WindowCaptureUnavailableReason =>
        LocalNativeDisplay() is null ? "Window recording requires a local, native X11 session." : null;

    /// <summary>Lists mapped top-level X11 client windows with their current root-relative bounds.</summary>
    public static IReadOnlyList<X11Window> ListWindows()
    {
        string displayName = LocalNativeDisplay() ??
            throw new CaptureUnavailableException("Window recording requires a local, native X11 session.");
        IntPtr display = XOpenDisplay(displayName);
        if (display == IntPtr.Zero)
        {
            throw new CaptureUnavailableException("The X11 display could not be opened.");
        }

        try
        {
            if (IsXWayland(display))
            {
                throw new CaptureUnavailableException("Window recording requires native X11 and is not supported through XWayland.");
            }

            IntPtr root = XDefaultRootWindow(display);
            (int rootWidth, int rootHeight) = ReadRootSize(display, root);
            IntPtr clientListAtom = XInternAtom(display, "_NET_CLIENT_LIST", 1);
            IntPtr[] ids = clientListAtom != IntPtr.Zero
                ? ReadWindowIdList(display, root, clientListAtom)
                : [];
            var windows = new List<X11Window>();
            foreach (IntPtr window in ids.Take(MaxWindowCount))
            {
                if (TryReadWindow(display, root, window, rootWidth, rootHeight) is { } info)
                {
                    windows.Add(info);
                }
            }

            return windows
                .OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(w => w.Bounds.Top)
                .ThenBy(w => w.Bounds.Left)
                .ToList();
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    internal static SKRectI? GetWindowBounds(int x, int y, int width, int height, int rootWidth, int rootHeight)
    {
        int left = Math.Max(0, x);
        int top = Math.Max(0, y);
        int right = Math.Min(rootWidth, x + width);
        int bottom = Math.Min(rootHeight, y + height);
        if (right - left < 32 || bottom - top < 32)
        {
            return null;
        }

        return new SKRectI(left, top, right, bottom);
    }

    private static X11Window? TryReadWindow(IntPtr display, IntPtr root, IntPtr window, int rootWidth, int rootHeight)
    {
        if (XGetGeometry(display, window, out _, out _, out _, out int width, out int height, out _, out _) == 0)
        {
            return null;
        }

        if (XTranslateCoordinates(display, window, root, 0, 0, out int rootX, out int rootY, out _) == 0)
        {
            return null;
        }

        if (GetWindowBounds(rootX, rootY, width, height, rootWidth, rootHeight) is not { } bounds)
        {
            return null;
        }

        string title = ReadWindowTitle(display, window);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Window";
        }

        return new X11Window(title, bounds);
    }

    private static IntPtr[] ReadWindowIdList(IntPtr display, IntPtr root, IntPtr atom)
    {
        if (XGetWindowProperty(display, root, atom, 0, MaxWindowCount, 0, IntPtr.Zero,
                out _, out int format, out ulong count, out _, out IntPtr prop) != 0 || prop == IntPtr.Zero)
        {
            return [];
        }

        try
        {
            if (format != 32)
            {
                return [];
            }

            int length = (int)Math.Min(count, (ulong)MaxWindowCount);
            var ids = new IntPtr[length];
            for (int i = 0; i < length; i++)
            {
                ids[i] = (IntPtr)Marshal.ReadInt64(prop, i * 8);
            }

            return ids;
        }
        finally
        {
            XFree(prop);
        }
    }

    private static string ReadWindowTitle(IntPtr display, IntPtr window)
    {
        IntPtr utf8 = XInternAtom(display, "UTF8_STRING", 1);
        IntPtr nameAtom = XInternAtom(display, "_NET_WM_NAME", 1);
        if (utf8 != IntPtr.Zero && nameAtom != IntPtr.Zero &&
            XGetWindowProperty(display, window, nameAtom, 0, 1024, 0, utf8,
                out _, out int format, out ulong count, out _, out IntPtr prop) == 0 && prop != IntPtr.Zero)
        {
            try
            {
                if (format == 8 && count > 0)
                {
                    string title = Marshal.PtrToStringUTF8(prop, (int)count) ?? "";
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        return title.Trim();
                    }
                }
            }
            finally
            {
                XFree(prop);
            }
        }

        if (XFetchName(display, window, out IntPtr name) != 0 && name != IntPtr.Zero)
        {
            try
            {
                return (Marshal.PtrToStringAnsi(name) ?? "").Trim();
            }
            finally
            {
                XFree(name);
            }
        }

        return "";
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XInternAtom(IntPtr display, string name, int onlyIfExists);

    [DllImport("libX11.so.6")]
    private static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property,
        long longOffset, long longLength, int delete, IntPtr reqType,
        out IntPtr actualType, out int actualFormat, out ulong nitems, out ulong bytesAfter, out IntPtr propReturn);

    [DllImport("libX11.so.6")]
    private static extern int XFetchName(IntPtr display, IntPtr window, out IntPtr name);

    [DllImport("libX11.so.6")]
    private static extern int XTranslateCoordinates(IntPtr display, IntPtr srcWindow, IntPtr destWindow,
        int srcX, int srcY, out int destX, out int destY, out IntPtr child);
}
