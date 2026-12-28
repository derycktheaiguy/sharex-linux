// ShareX Linux: replaces Tools/MouseHighlighter/MouseHighlighterMouseHook.cs with XInput2 raw events. GPL-3.0-or-later.
using ShareX.HelpersLib;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

/// <summary>Watches the pointer on its own X11 connection, without grabbing it or changing what other windows receive.</summary>
internal sealed class MouseHighlighterMouseHook : IDisposable
{
    private const int GenericEvent = 35, RawButtonPress = 15, RawButtonRelease = 16, RawMotion = 17;
    private readonly MouseHighlighterInputBuffer _input;
    private readonly Thread _thread;
    private volatile bool _stopRequested;
    private Exception? _failure;

    public Exception? Failure => Volatile.Read(ref _failure);

    public MouseHighlighterMouseHook(MouseHighlighterInputBuffer input)
    {
        if (LinuxStrings.ShowWaylandNotice) throw new PlatformNotSupportedException(LinuxStrings.HighlighterOnWayland);
        _input = input;
        TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(initialized)) { IsBackground = true, Name = "ShareX mouse highlighter input" };
        _thread.Start();
        try { initialized.Task.GetAwaiter().GetResult(); }
        catch { _thread.Join(); throw; }
    }

    private void Run(TaskCompletionSource initialized)
    {
        nint display = 0;
        try
        {
            display = X11.XOpenDisplay(null);
            if (display == 0) throw new InvalidOperationException("The X server is not available.");
            int major = 2, minor = 2;
            if (XQueryExtension(display, "XInputExtension", out int opcode, out _, out _) == 0 || XIQueryVersion(display, ref major, ref minor) != 0)
                throw new PlatformNotSupportedException("The X server does not support XInput 2.");
            nint root = X11.XDefaultRootWindow(display);
            Select(display, root);
            X11.XSync(display, 0);
            initialized.SetResult();

            PollDescriptor poll = new() { Descriptor = XConnectionNumber(display), Events = 1 }; // POLLIN
            while (!_stopRequested)
            {
                bool moved = false;
                while (X11.XPending(display) > 0)
                {
                    X11.XNextEvent(display, out X11.XKeyEvent raw);
                    ref EventCookie cookie = ref System.Runtime.CompilerServices.Unsafe.As<X11.XKeyEvent, EventCookie>(ref raw);
                    if (cookie.Type != GenericEvent || cookie.Extension != opcode) continue;
                    if (cookie.EventType == RawMotion) moved = true;
                    else if (cookie.EventType is RawButtonPress or RawButtonRelease && XGetEventData(display, ref cookie) != 0)
                    {
                        int button = Marshal.ReadInt32(cookie.Data, 56); // XIRawEvent.detail
                        XFreeEventData(display, ref cookie);
                        PublishButton(display, root, button, cookie.EventType == RawButtonPress);
                    }
                }
                if (moved) _input.SetPosition(Position(display, root));
                if (Poll(ref poll, 1, 100) > 0 && (poll.Returned & 0x38) != 0) // POLLERR | POLLHUP | POLLNVAL
                    throw new InvalidOperationException("The connection to the X server was lost.");
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _failure, ex);
            initialized.TrySetException(ex);
        }
        finally { if (display != 0) X11.XCloseDisplay(display); }
    }

    private void PublishButton(nint display, nint root, int button, bool pressed)
    {
        // Raw events carry the physical button. The pointer map holds a left-handed swap.
        byte[] map = new byte[32];
        int count = XGetPointerMapping(display, map, map.Length);
        MouseHighlightButton? logical = Logical(button, map.AsSpan(0, Math.Min(count, map.Length)));
        if (logical == null) return;
        Point position = Position(display, root);
        _input.SetPosition(position);
        _input.PublishButton(new MouseHighlighterButtonEvent(logical.Value, pressed, position, Stopwatch.GetTimestamp()));
    }

    internal static MouseHighlightButton? Logical(int button, ReadOnlySpan<byte> map) =>
        (button >= 1 && button <= map.Length ? map[button - 1] : button) switch
        {
            1 => MouseHighlightButton.Primary,
            2 => MouseHighlightButton.Middle,
            3 => MouseHighlightButton.Secondary,
            _ => null
        };

    private Point Position(nint display, nint root) =>
        X11.XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out _) != 0 ? new Point(x, y) : _input.Position;

    private static unsafe void Select(nint display, nint root)
    {
        byte* bits = stackalloc byte[4];
        *(int*)bits = 0;
        foreach (int type in new[] { RawButtonPress, RawButtonRelease, RawMotion }) bits[type >> 3] |= (byte)(1 << (type & 7));
        EventMask mask = new() { Device = 1, Length = 4, Mask = (nint)bits }; // XIAllMasterDevices
        XISelectEvents(display, root, ref mask, 1);
    }

    public void Dispose()
    {
        _stopRequested = true;
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventCookie
    {
        public int Type; public nuint Serial; public int SendEvent; public nint Display; public int Extension, EventType; public uint Cookie; public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventMask { public int Device, Length; public nint Mask; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor { public int Descriptor; public short Events, Returned; }

    [DllImport("libc", EntryPoint = "poll")] private static extern int Poll(ref PollDescriptor descriptors, nuint count, int timeout);
    [DllImport("libX11.so.6")] private static extern int XConnectionNumber(nint display);
    [DllImport("libX11.so.6")] private static extern int XQueryExtension(nint display, string name, out int opcode, out int firstEvent, out int firstError);
    [DllImport("libX11.so.6")] private static extern int XGetEventData(nint display, ref EventCookie cookie);
    [DllImport("libX11.so.6")] private static extern void XFreeEventData(nint display, ref EventCookie cookie);
    [DllImport("libX11.so.6")] private static extern int XGetPointerMapping(nint display, byte[] map, int length);
    [DllImport("libXi.so.6")] private static extern int XIQueryVersion(nint display, ref int major, ref int minor);
    [DllImport("libXi.so.6")] private static extern int XISelectEvents(nint display, nint window, ref EventMask masks, int count);
}
