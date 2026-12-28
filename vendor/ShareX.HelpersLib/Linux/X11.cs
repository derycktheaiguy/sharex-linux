// ShareX Linux: X11 access used in place of Win32. GPL-3.0-or-later.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ShareX.HelpersLib;

/// <summary>One shared, locked X11 connection. On Wayland this is XWayland, so only X11 windows are visible.</summary>
public static class X11
{
    private const string Lib = "libX11.so.6";
    private static readonly object Sync = new();
    private static readonly Dictionary<string, nint> Atoms = new();
    private static readonly ErrorHandler IgnoreErrors = (_, _) => 0;
    private static nint display;
    private static bool opened;

    public static bool IsWaylandSession =>
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public static T Use<T>(Func<nint, nint, T> action, T fallback)
    {
        lock (Sync)
        {
            if (!opened)
            {
                opened = true;
                try { display = XOpenDisplay(null); }
                catch (DllNotFoundException) { }
            }
            if (display == 0) return fallback;
            // Windows can disappear between two requests; the default handler would terminate the process.
            nint previous = XSetErrorHandler(IgnoreErrors);
            try
            {
                T result = action(display, XDefaultRootWindow(display));
                XSync(display, 0);
                return result;
            }
            finally { XSetErrorHandler(previous); }
        }
    }

    public static nint Atom(nint d, string name)
    {
        if (!Atoms.TryGetValue(name, out nint atom)) Atoms[name] = atom = XInternAtom(d, name, 0);
        return atom;
    }

    public static long[] GetLongs(nint d, nint window, string property)
    {
        if (XGetWindowProperty(d, window, Atom(d, property), 0, 4096, 0, 0, out _, out int format, out nuint count, out _, out nint data) != 0 || data == 0)
            return [];
        try
        {
            if (format != 32) return [];
            long[] values = new long[(int)count];
            Marshal.Copy(data, values, 0, values.Length);
            return values;
        }
        finally { XFree(data); }
    }

    public static byte[] GetBytes(nint d, nint window, string property)
    {
        if (XGetWindowProperty(d, window, Atom(d, property), 0, 4096, 0, 0, out _, out int format, out nuint count, out _, out nint data) != 0 || data == 0)
            return [];
        try
        {
            if (format != 8) return [];
            byte[] values = new byte[(int)count];
            Marshal.Copy(data, values, 0, values.Length);
            return values;
        }
        finally { XFree(data); }
    }

    public static string GetTitle(nint d, nint window)
    {
        byte[] name = GetBytes(d, window, "_NET_WM_NAME");
        return name.Length > 0 ? Encoding.UTF8.GetString(name) : Encoding.Latin1.GetString(GetBytes(d, window, "WM_NAME")).TrimEnd('\0');
    }

    public static void SetLongs(nint d, nint window, string property, string type, params long[] values) =>
        XChangeProperty(d, window, Atom(d, property), Atom(d, type), 32, 0, values, values.Length);

    public static bool HasState(nint d, nint window, string state) => Array.IndexOf(GetLongs(d, window, "_NET_WM_STATE"), (long)Atom(d, state)) >= 0;

    public static void SetState(nint d, nint root, nint window, bool enabled, string first, string? second = null) =>
        SendToRoot(d, root, window, "_NET_WM_STATE", enabled ? 1 : 0, Atom(d, first), second == null ? 0 : Atom(d, second), 2, 0);

    public static void SendToRoot(nint d, nint root, nint window, string message, long a, long b, long c, long e, long f)
    {
        XEvent ev = new() { Type = 33, SendEvent = 1, Display = d, Window = window, MessageType = Atom(d, message), Format = 32, D0 = a, D1 = b, D2 = c, D3 = e, D4 = f };
        XSendEvent(d, root, 0, (nint)0x180000, ref ev);
        XFlush(d);
    }

    public static Rectangle GetBounds(nint d, nint root, nint window)
    {
        if (XGetGeometry(d, window, out _, out _, out _, out uint width, out uint height, out _, out _) == 0) return Rectangle.Empty;
        XTranslateCoordinates(d, window, root, 0, 0, out int x, out int y, out _);
        return new Rectangle(x, y, (int)width, (int)height);
    }

    /// <summary>Window bounds including server-side decorations and excluding client-side shadows.</summary>
    public static Rectangle GetFrameBounds(nint d, nint root, nint window)
    {
        Rectangle r = GetBounds(d, root, window);
        if (r.IsEmpty) return r;
        long[] shadow = GetLongs(d, window, "_GTK_FRAME_EXTENTS");
        if (shadow.Length == 4)
            return Rectangle.FromLTRB(r.Left + (int)shadow[0], r.Top + (int)shadow[2], r.Right - (int)shadow[1], r.Bottom - (int)shadow[3]);
        long[] frame = GetLongs(d, window, "_NET_FRAME_EXTENTS");
        return frame.Length == 4
            ? Rectangle.FromLTRB(r.Left - (int)frame[0], r.Top - (int)frame[2], r.Right + (int)frame[1], r.Bottom + (int)frame[3]) : r;
    }

    /// <summary>Managed windows, topmost first as EnumWindows reports them.</summary>
    public static nint[] GetWindows() => Use((d, root) =>
    {
        long[] ids = GetLongs(d, root, "_NET_CLIENT_LIST_STACKING");
        if (ids.Length == 0) ids = GetLongs(d, root, "_NET_CLIENT_LIST");
        nint[] result = new nint[ids.Length];
        for (int i = 0; i < ids.Length; i++) result[i] = (nint)ids[ids.Length - 1 - i];
        return result;
    }, []);

    internal delegate int ErrorHandler(nint display, nint error);

    [StructLayout(LayoutKind.Sequential, Size = 192)]
    public struct XEvent
    {
        public int Type; public nuint Serial; public int SendEvent; public nint Display; public nint Window;
        public nint MessageType; public int Format; public long D0, D1, D2, D3, D4;
    }

    [StructLayout(LayoutKind.Sequential, Size = 192)]
    public struct XKeyEvent
    {
        public int Type; public nuint Serial; public int SendEvent; public nint Display, Window, Root, Subwindow; public nuint Time;
        public int X, Y, XRoot, YRoot; public uint State, KeyCode; public int SameScreen;
    }

    [DllImport(Lib)] public static extern nint XOpenDisplay(string? name);
    [DllImport(Lib)] public static extern int XCloseDisplay(nint d);
    [DllImport(Lib)] public static extern nint XDefaultRootWindow(nint d);
    [DllImport(Lib)] internal static extern nint XSetErrorHandler(ErrorHandler handler);
    [DllImport(Lib)] internal static extern nint XSetErrorHandler(nint handler);
    [DllImport(Lib)] public static extern int XSync(nint d, int discard);
    [DllImport(Lib)] public static extern int XFlush(nint d);
    [DllImport(Lib)] public static extern int XFree(nint data);
    [DllImport(Lib)] public static extern nint XInternAtom(nint d, string name, int onlyIfExists);
    [DllImport(Lib)] public static extern int XPending(nint d);
    [DllImport(Lib)] public static extern int XNextEvent(nint d, out XKeyEvent e);
    [DllImport(Lib)] public static extern nuint XStringToKeysym(string name);
    [DllImport(Lib)] public static extern byte XKeysymToKeycode(nint d, nuint keysym);
    [DllImport(Lib)] public static extern int XGrabKey(nint d, int keycode, uint modifiers, nint window, int owner, int pointer, int keyboard);
    [DllImport(Lib)] public static extern int XUngrabKey(nint d, int keycode, uint modifiers, nint window);
    [DllImport(Lib)] public static extern int XQueryKeymap(nint d, byte[] keys);
    [DllImport(Lib)] public static extern int XQueryPointer(nint d, nint w, out nint root, out nint child, out int rx, out int ry, out int wx, out int wy, out uint mask);
    [DllImport(Lib)] public static extern int XWarpPointer(nint d, nint from, nint to, int sx, int sy, uint sw, uint sh, int x, int y);
    [DllImport(Lib)] public static extern int XGetGeometry(nint d, nint w, out nint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [DllImport(Lib)] public static extern int XTranslateCoordinates(nint d, nint from, nint to, int x, int y, out int rx, out int ry, out nint child);
    [DllImport(Lib)] public static extern int XMoveResizeWindow(nint d, nint w, int x, int y, uint width, uint height);
    [DllImport(Lib)] public static extern int XMoveWindow(nint d, nint w, int x, int y);
    [DllImport(Lib)] public static extern int XResizeWindow(nint d, nint w, uint width, uint height);
    [DllImport(Lib)] public static extern int XRaiseWindow(nint d, nint w);
    [DllImport(Lib)] public static extern int XMapWindow(nint d, nint w);
    [DllImport(Lib)] public static extern int XUnmapWindow(nint d, nint w);
    [DllImport(Lib)] public static extern int XIconifyWindow(nint d, nint w, int screen);
    [DllImport(Lib)] public static extern int XDeleteProperty(nint d, nint w, nint property);
    [DllImport(Lib)] public static extern int XSendEvent(nint d, nint w, int propagate, nint mask, ref XEvent e);
    [DllImport(Lib)] private static extern int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, long[] data, int count);
    [DllImport(Lib)] private static extern int XGetWindowProperty(nint d, nint w, nint property, long offset, long length, int delete, nint type,
        out nint actualType, out int format, out nuint count, out nuint after, out nint data);
    [DllImport(Lib)] public static extern nint XGetImage(nint d, nint w, int x, int y, uint width, uint height, nuint planes, int format);
    [DllImport(Lib)] public static extern int XDestroyImage(nint image);
    [DllImport("libXtst.so.6")] public static extern int XTestFakeButtonEvent(nint d, uint button, int press, nuint delay);
    [DllImport("libXtst.so.6")] public static extern int XTestFakeKeyEvent(nint d, uint keycode, int press, nuint delay);
}
