// ShareX Linux: global hotkeys through X11 grabs or the GlobalShortcuts portal. GPL-3.0-or-later.
#nullable enable
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus;

namespace ShareX.HelpersLib;

public sealed class LinuxHotkeyHost : IHotkeyHost
{
    private static readonly uint[] LockMasks = [0, 2, 16, 18]; // None, Caps Lock, Num Lock, both.
    private readonly Dictionary<ushort, HotkeyInfo> hotkeys = new();
    private readonly Dictionary<(uint Key, uint Modifiers), ushort> grabs = new();
    private readonly Stopwatch repeat = Stopwatch.StartNew();
    private readonly bool wayland = X11.IsWaylandSession;
    private readonly DispatcherTimer? poll;
    private readonly DispatcherTimer? bind;
    private readonly SemaphoreSlim binding = new(1, 1);
    private nint display, root;
    private ushort lastId;
    private static bool grabFailed;
    private static readonly X11.ErrorHandler OnGrabError = (_, _) => { grabFailed = true; return 0; };
    private ObjectPath? session;
    private IDisposable? activated;

    public event HotkeyEventHandler? HotkeyPress;
    public event EventHandler? Closed;
    public event EventHandler<NativeWindowMessageEventArgs>? NativeMessageReceived { add { } remove { } }

    public IntPtr Handle => IntPtr.Zero;
    public bool IsDisposed { get; private set; }
    public int HotkeyRepeatLimit { get; set; } = 1000;

    public LinuxHotkeyHost()
    {
        if (wayland)
        {
            // The portal binds a whole set at once and asks the user, so wait until registration settles.
            bind = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            bind.Tick += async (_, _) => { bind.Stop(); await BindPortalAsync(); };
            return;
        }
        display = X11.XOpenDisplay(null);
        if (display == 0) return;
        root = X11.XDefaultRootWindow(display);
        poll = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) => ReadKeys());
        poll.Start();
    }

    public void Initialize() { }

    public void RegisterHotkey(HotkeyInfo info)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (info == null || info.Status == HotkeyStatus.Registered) return;
        if (!info.IsValidHotkey) { info.Status = HotkeyStatus.NotConfigured; return; }
        string? keysym = LinuxKeys.GetKeysym(info.KeyCode);
        if (keysym == null || (!wayland && !Grab(info, keysym))) { info.Status = HotkeyStatus.Failed; return; }
        if (info.ID == 0) info.ID = ++lastId;
        hotkeys[info.ID] = info;
        if (!wayland) grabs[(X11.XKeysymToKeycode(display, X11.XStringToKeysym(keysym)), LinuxKeys.GetX11Modifiers(info))] = info.ID;
        info.Status = HotkeyStatus.Registered;
        bind?.Stop();
        bind?.Start();
    }

    private bool Grab(HotkeyInfo info, string keysym)
    {
        if (display == 0) return false;
        byte code = X11.XKeysymToKeycode(display, X11.XStringToKeysym(keysym));
        if (code == 0) return false;
        uint modifiers = LinuxKeys.GetX11Modifiers(info);
        X11.XSync(display, 0);
        grabFailed = false;
        nint previous = X11.XSetErrorHandler(OnGrabError);
        try
        {
            foreach (uint mask in LockMasks) X11.XGrabKey(display, code, modifiers | mask, root, 0, 1, 1);
            X11.XSync(display, 0); // BadAccess arrives here when another program owns the key.
        }
        finally { X11.XSetErrorHandler(previous); }
        if (!grabFailed) return true;
        foreach (uint mask in LockMasks) X11.XUngrabKey(display, code, modifiers | mask, root);
        X11.XSync(display, 0);
        return false;
    }

    public bool UnregisterHotkey(HotkeyInfo info)
    {
        if (info == null || !hotkeys.Remove(info.ID)) return false;
        if (!wayland)
        {
            foreach ((uint Key, uint Modifiers) grab in grabs.Where(x => x.Value == info.ID).Select(x => x.Key).ToArray())
            {
                foreach (uint mask in LockMasks) X11.XUngrabKey(display, (int)grab.Key, grab.Modifiers | mask, root);
                grabs.Remove(grab);
            }
            X11.XFlush(display);
        }
        info.ID = 0;
        info.Status = HotkeyStatus.NotConfigured;
        bind?.Stop();
        bind?.Start();
        return true;
    }

    private void ReadKeys()
    {
        while (display != 0 && X11.XPending(display) > 0)
        {
            X11.XNextEvent(display, out X11.XKeyEvent e);
            if (e.Type == 2 && grabs.TryGetValue((e.KeyCode, e.State & (1 | 4 | 8 | 64)), out ushort id)) Press(id);
        }
    }

    private void Press(ushort id)
    {
        if (IsDisposed || !hotkeys.TryGetValue(id, out HotkeyInfo? info)) return;
        if (HotkeyRepeatLimit > 0)
        {
            if (repeat.ElapsedMilliseconds < HotkeyRepeatLimit) return;
            repeat.Restart();
        }
        HotkeyPress?.Invoke(id, info.KeyCode, info.ModifiersEnum);
    }

    private async Task BindPortalAsync()
    {
        await binding.WaitAsync();
        HotkeyInfo[] requested = hotkeys.Values.ToArray();
        try
        {
            if (IsDisposed) return;
            await ClosePortalAsync();
            if (requested.Length == 0) return;
            IGlobalShortcutsPortal portal = await LinuxPortal.GetAsync<IGlobalShortcutsPortal>();
            IDictionary<string, object>? created = await LinuxPortal.RequestAsync(token => portal.CreateSessionAsync(new Dictionary<string, object>
            {
                ["handle_token"] = token, ["session_handle_token"] = "sharex_hotkeys_" + Guid.NewGuid().ToString("N")
            }), TimeSpan.FromSeconds(20));
            if (created == null) throw new InvalidOperationException("The desktop declined global shortcuts.");
            ObjectPath handle = new(created["session_handle"].ToString()!);
            session = handle;
            activated = await portal.WatchActivatedAsync(e =>
            {
                // Identify by key: hotkey numbers change between runs but the desktop remembers shortcut names.
                if (e.Session == handle) Dispatcher.UIThread.Post(() =>
                {
                    HotkeyInfo? info = hotkeys.Values.FirstOrDefault(x => LinuxKeys.GetPortalId(x) == e.Id);
                    if (info != null) Press(info.ID);
                });
            });
            (string, IDictionary<string, object>)[] shortcuts = requested.DistinctBy(LinuxKeys.GetPortalId).Select(x =>
                (LinuxKeys.GetPortalId(x), (IDictionary<string, object>)new Dictionary<string, object>
                {
                    ["description"] = "ShareX " + x, ["preferred_trigger"] = LinuxKeys.GetTrigger(x)
                })).ToArray();
            IDictionary<string, object>? bound = await LinuxPortal.RequestAsync(token => portal.BindShortcutsAsync(handle, shortcuts, "",
                new Dictionary<string, object> { ["handle_token"] = token }), TimeSpan.FromMinutes(5));
            if (bound == null) throw new InvalidOperationException("Global shortcuts were not approved.");
            DebugHelper.WriteLine($"Global shortcuts bound through the desktop portal: {shortcuts.Length}");
        }
        catch (Exception e)
        {
            DebugHelper.WriteException(e, "Global shortcuts are unavailable.");
            foreach (HotkeyInfo info in requested) info.Status = HotkeyStatus.Failed;
        }
        finally { binding.Release(); }
    }

    private async Task ClosePortalAsync()
    {
        activated?.Dispose();
        activated = null;
        if (session is not ObjectPath path) return;
        session = null;
        try { await (await LinuxPortal.GetSessionAsync(path)).CloseAsync(); }
        catch (DBusException) { }
    }

    public void Close()
    {
        if (IsDisposed) return;
        Closed?.Invoke(this, EventArgs.Empty);
        IsDisposed = true;
        poll?.Stop();
        bind?.Stop();
        activated?.Dispose(); // The portal ends the session with the bus connection.
        if (display != 0) X11.XCloseDisplay(display); // Also releases every grab.
        display = 0;
    }

    public void Dispose() => Close();
}

public static class LinuxKeys
{
    public static uint GetX11Modifiers(HotkeyInfo info) => (info.Shift ? 1u : 0) | (info.Control ? 4u : 0) | (info.Alt ? 8u : 0) | (info.Win ? 64u : 0);

    public static string GetTrigger(HotkeyInfo info) => string.Concat(info.Control ? "CTRL+" : "", info.Alt ? "ALT+" : "",
        info.Shift ? "SHIFT+" : "", info.Win ? "LOGO+" : "") + GetKeysym(info.KeyCode);

    public static string GetPortalId(HotkeyInfo info) => "sharex-" + GetTrigger(info).Replace('+', '-').ToLowerInvariant();

    public static string? GetKeysym(InputKey key) => key switch
    {
        >= InputKey.A and <= InputKey.Z => ((char)('a' + (key - InputKey.A))).ToString(),
        >= InputKey.D0 and <= InputKey.D9 => ((char)('0' + (key - InputKey.D0))).ToString(),
        >= InputKey.NumPad0 and <= InputKey.NumPad9 => "KP_" + (key - InputKey.NumPad0),
        >= InputKey.F1 and <= InputKey.F24 => "F" + (key - InputKey.F1 + 1),
        InputKey.PrintScreen or InputKey.Print => "Print",
        InputKey.Pause => "Pause", InputKey.Scroll => "Scroll_Lock", InputKey.Escape => "Escape", InputKey.Tab => "Tab",
        InputKey.Return => "Return", InputKey.Space => "space", InputKey.Back => "BackSpace", InputKey.Insert => "Insert",
        InputKey.Delete => "Delete", InputKey.Home => "Home", InputKey.End => "End", InputKey.PageUp => "Prior", InputKey.PageDown => "Next",
        InputKey.Left => "Left", InputKey.Right => "Right", InputKey.Up => "Up", InputKey.Down => "Down", InputKey.Apps => "Menu",
        InputKey.Multiply => "KP_Multiply", InputKey.Add => "KP_Add", InputKey.Subtract => "KP_Subtract", InputKey.Decimal => "KP_Decimal",
        InputKey.Divide => "KP_Divide", InputKey.OemSemicolon => "semicolon", InputKey.Oemplus => "equal", InputKey.Oemcomma => "comma",
        InputKey.OemMinus => "minus", InputKey.OemPeriod => "period", InputKey.OemQuestion => "slash", InputKey.Oemtilde => "grave",
        InputKey.OemOpenBrackets => "bracketleft", InputKey.OemPipe => "backslash", InputKey.OemCloseBrackets => "bracketright",
        InputKey.OemQuotes => "apostrophe", InputKey.OemBackslash => "less", InputKey.VolumeMute => "XF86AudioMute",
        InputKey.VolumeDown => "XF86AudioLowerVolume", InputKey.VolumeUp => "XF86AudioRaiseVolume", InputKey.MediaNextTrack => "XF86AudioNext",
        InputKey.MediaPreviousTrack => "XF86AudioPrev", InputKey.MediaStop => "XF86AudioStop", InputKey.MediaPlayPause => "XF86AudioPlay",
        _ => null
    };
}
