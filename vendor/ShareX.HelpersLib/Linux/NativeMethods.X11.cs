// ShareX Linux: the Win32 calls ShareX depends on, implemented with X11/EWMH. GPL-3.0-or-later.
using System;
using System.Drawing;
using System.Text;

namespace ShareX.HelpersLib
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    public static partial class NativeMethods
    {
        private static bool Has(IntPtr handle) => handle != IntPtr.Zero;

        public static bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam)
        {
            foreach (nint window in X11.GetWindows())
                if (!lpEnumFunc(window, lParam)) return false;
            return true;
        }

        public static bool GetCursorPos(out POINT lpPoint)
        {
            Point point = X11.Use((d, root) => X11.XQueryPointer(d, root, out _, out _, out int x, out int y, out _, out _, out _) != 0
                ? new Point(x, y) : Point.Empty, Point.Empty);
            lpPoint = new POINT(point.X, point.Y);
            return true;
        }

        public static uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize)
        {
            // XTest reaches X11 windows only. Report failure on Wayland instead of pretending the input arrived.
            if (X11.IsWaylandSession) return 0;
            return X11.Use((d, root) =>
            {
                uint sent = 0;
                foreach (INPUT input in pInputs)
                {
                    if (input.Type == InputType.InputMouse) SendMouse(d, input.Data.Mouse);
                    else if (input.Type == InputType.InputKeyboard)
                    {
                        string keysym = LinuxKeys.GetKeysym((InputKey)(int)input.Data.Keyboard.wVk) ?? (int)input.Data.Keyboard.wVk switch
                        {
                            0x10 or 0xA0 => "Shift_L", 0x11 or 0xA2 => "Control_L", 0x12 or 0xA4 => "Alt_L", 0x5B => "Super_L", _ => null
                        };
                        byte code = keysym == null ? (byte)0 : X11.XKeysymToKeycode(d, X11.XStringToKeysym(keysym));
                        if (code == 0) break;
                        X11.XTestFakeKeyEvent(d, code, input.Data.Keyboard.dwFlags.HasFlag(KeyboardEventFlags.KEYEVENTF_KEYUP) ? 0 : 1, 0);
                    }
                    else break;
                    sent++;
                }
                X11.XFlush(d);
                return sent;
            }, 0u);
        }

        private static void SendMouse(nint d, MOUSEINPUT mouse)
        {
            void Button(MouseEventFlags flag, uint button, int press)
            {
                if (mouse.dwFlags.HasFlag(flag)) X11.XTestFakeButtonEvent(d, button, press, 0);
            }
            Button(MouseEventFlags.MOUSEEVENTF_LEFTDOWN, 1, 1);
            Button(MouseEventFlags.MOUSEEVENTF_LEFTUP, 1, 0);
            Button(MouseEventFlags.MOUSEEVENTF_MIDDLEDOWN, 2, 1);
            Button(MouseEventFlags.MOUSEEVENTF_MIDDLEUP, 2, 0);
            Button(MouseEventFlags.MOUSEEVENTF_RIGHTDOWN, 3, 1);
            Button(MouseEventFlags.MOUSEEVENTF_RIGHTUP, 3, 0);
            if (!mouse.dwFlags.HasFlag(MouseEventFlags.MOUSEEVENTF_WHEEL)) return;
            int delta = unchecked((int)mouse.mouseData);
            for (int i = 0; i < Math.Abs(delta) / 120; i++) // X11 reports one wheel notch as a click of button 4 or 5.
            {
                X11.XTestFakeButtonEvent(d, delta > 0 ? 4u : 5u, 1, 0);
                X11.XTestFakeButtonEvent(d, delta > 0 ? 4u : 5u, 0, 0);
            }
        }

        public static bool SetCursorPos(int x, int y) => X11.Use((d, root) => X11.XWarpPointer(d, 0, root, 0, 0, 0, 0, x, y) != 0, false);

        public static IntPtr GetForegroundWindow() => X11.Use((d, root) =>
        {
            long[] active = X11.GetLongs(d, root, "_NET_ACTIVE_WINDOW");
            return active.Length > 0 ? (nint)active[0] : 0;
        }, 0);

        public static bool SetForegroundWindow(IntPtr hWnd) => Has(hWnd) && X11.Use((d, root) =>
        {
            X11.SendToRoot(d, root, hWnd, "_NET_ACTIVE_WINDOW", 2, 0, 0, 0, 0);
            return true;
        }, false);

        public static IntPtr GetDesktopWindow() => X11.Use((_, root) => root, 0);

        public static bool GetWindowRect(IntPtr hWnd, out RECT lpRect)
        {
            Rectangle bounds = Has(hWnd) ? X11.Use((d, root) => X11.GetFrameBounds(d, root, hWnd), Rectangle.Empty) : Rectangle.Empty;
            lpRect = new RECT(bounds);
            return !bounds.IsEmpty;
        }

        public static bool GetClientRect(IntPtr hWnd, out RECT lpRect)
        {
            Rectangle bounds = Has(hWnd) ? X11.Use((d, root) => X11.GetBounds(d, root, hWnd), Rectangle.Empty) : Rectangle.Empty;
            lpRect = new RECT(new Rectangle(Point.Empty, bounds.Size));
            return !bounds.IsEmpty;
        }

        public static bool ClientToScreen(IntPtr hWnd, ref Point lpPoint)
        {
            if (!Has(hWnd)) return false;
            Point origin = X11.Use((d, root) => X11.GetBounds(d, root, hWnd), Rectangle.Empty).Location;
            lpPoint.Offset(origin);
            return true;
        }

        public static int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute) =>
            GetWindowRect(hwnd, out pvAttribute) ? 0 : -1;

        private static string Title(IntPtr window) => Has(window) ? X11.Use((d, _) => X11.GetTitle(d, window), "") : "";

        public static int GetWindowTextLength(IntPtr hWnd) => Title(hWnd).Length;

        public static int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount) => Fill(lpString, Title(hWnd), nMaxCount);

        public static int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount)
        {
            if (!Has(hWnd)) return 0;
            // WM_CLASS holds "instance\0class\0"; the class is the stable application name.
            string[] parts = X11.Use((d, _) => Encoding.Latin1.GetString(X11.GetBytes(d, hWnd, "WM_CLASS")), "")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? 0 : Fill(lpClassName, parts[^1], nMaxCount);
        }

        private static int Fill(StringBuilder output, string text, int capacity)
        {
            if (text.Length >= capacity) text = text[..Math.Max(0, capacity - 1)];
            output.Clear().Append(text);
            return text.Length;
        }

        public static uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId)
        {
            long[] pid = Has(hWnd) ? X11.Use((d, _) => X11.GetLongs(d, hWnd, "_NET_WM_PID"), []) : [];
            lpdwProcessId = pid.Length > 0 ? (uint)pid[0] : 0;
            return lpdwProcessId;
        }

        public static bool IsWindowVisible(IntPtr hWnd) => Has(hWnd) && !IsIconic(hWnd) &&
            X11.Use((d, root) => !X11.GetBounds(d, root, hWnd).IsEmpty, false);

        public static bool IsIconic(IntPtr hWnd) => Has(hWnd) && X11.Use((d, _) => X11.HasState(d, hWnd, "_NET_WM_STATE_HIDDEN"), false);

        public static bool IsZoomed(IntPtr hWnd) => Has(hWnd) && X11.Use((d, _) =>
            X11.HasState(d, hWnd, "_NET_WM_STATE_MAXIMIZED_VERT") && X11.HasState(d, hWnd, "_NET_WM_STATE_MAXIMIZED_HORZ"), false);

        public static bool ShowWindow(IntPtr hWnd, int nCmdShow) => Has(hWnd) && X11.Use((d, root) =>
        {
            switch ((WindowShowStyle)nCmdShow)
            {
                case WindowShowStyle.Hide: X11.XUnmapWindow(d, hWnd); break;
                case WindowShowStyle.ShowMinimized or WindowShowStyle.Minimize: X11.XIconifyWindow(d, hWnd, 0); break;
                case WindowShowStyle.ShowMaximized:
                    X11.SetState(d, root, hWnd, true, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ"); break;
                default:
                    X11.XMapWindow(d, hWnd);
                    if ((WindowShowStyle)nCmdShow == WindowShowStyle.Restore)
                    {
                        X11.SetState(d, root, hWnd, false, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ");
                        X11.SendToRoot(d, root, hWnd, "_NET_ACTIVE_WINDOW", 2, 0, 0, 0, 0);
                    }
                    break;
            }
            return true;
        }, false);

        public static bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, SetWindowPosFlags uFlags) =>
            Has(hWnd) && X11.Use((d, root) =>
            {
                bool move = !uFlags.HasFlag(SetWindowPosFlags.SWP_NOMOVE), size = !uFlags.HasFlag(SetWindowPosFlags.SWP_NOSIZE) && cx > 0 && cy > 0;
                if (move && size) X11.XMoveResizeWindow(d, hWnd, X, Y, (uint)cx, (uint)cy);
                else if (move) X11.XMoveWindow(d, hWnd, X, Y);
                else if (size) X11.XResizeWindow(d, hWnd, (uint)cx, (uint)cy);
                if (uFlags.HasFlag(SetWindowPosFlags.SWP_NOZORDER)) return true;
                if (hWndInsertAfter == (IntPtr)NativeConstants.HWND_TOPMOST) X11.SetState(d, root, hWnd, true, "_NET_WM_STATE_ABOVE");
                else if (hWndInsertAfter == (IntPtr)NativeConstants.HWND_NOTOPMOST) X11.SetState(d, root, hWnd, false, "_NET_WM_STATE_ABOVE");
                else X11.XRaiseWindow(d, hWnd);
                return true;
            }, false);

        private const long Decorated = (long)(WindowStyles.WS_CAPTION | WindowStyles.WS_THICKFRAME);

        public static IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex) => !Has(hWnd) ? IntPtr.Zero : X11.Use((d, _) =>
        {
            if (nIndex == NativeConstants.GWL_STYLE)
            {
                long[] hints = X11.GetLongs(d, hWnd, "_MOTIF_WM_HINTS");
                bool borderless = hints.Length >= 3 && (hints[0] & 2) != 0 && hints[2] == 0;
                return (nint)((long)WindowStyles.WS_VISIBLE | (borderless ? 0 : Decorated));
            }
            if (nIndex != NativeConstants.GWL_EXSTYLE) return 0;
            long style = X11.HasState(d, hWnd, "_NET_WM_STATE_ABOVE") ? (long)WindowStyles.WS_EX_TOPMOST : 0;
            if (X11.GetLongs(d, hWnd, "_NET_WM_WINDOW_OPACITY").Length > 0) style |= (long)WindowStyles.WS_EX_LAYERED;
            if (X11.HasState(d, hWnd, "_NET_WM_STATE_SKIP_TASKBAR")) style |= (long)WindowStyles.WS_EX_TOOLWINDOW;
            return (nint)style;
        }, 0);

        public static IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong) => !Has(hWnd) ? IntPtr.Zero : X11.Use((d, _) =>
        {
            if (nIndex == NativeConstants.GWL_STYLE)
                X11.SetLongs(d, hWnd, "_MOTIF_WM_HINTS", "_MOTIF_WM_HINTS", 2, 0, ((long)dwNewLong & (long)WindowStyles.WS_CAPTION) != 0 ? 1 : 0, 0, 0);
            else if (nIndex == NativeConstants.GWL_EXSTYLE && ((long)dwNewLong & (long)WindowStyles.WS_EX_LAYERED) == 0)
                X11.XDeleteProperty(d, hWnd, X11.Atom(d, "_NET_WM_WINDOW_OPACITY"));
            return (nint)1;
        }, 0);

        public static bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags) => Has(hwnd) && X11.Use((d, _) =>
        {
            X11.SetLongs(d, hwnd, "_NET_WM_WINDOW_OPACITY", "CARDINAL", bAlpha * 0x01010101L);
            return true;
        }, false);

        public static bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags)
        {
            crKey = 0;
            dwFlags = (uint)NativeConstants.LWA_ALPHA;
            long[] opacity = Has(hwnd) ? X11.Use((d, _) => X11.GetLongs(d, hwnd, "_NET_WM_WINDOW_OPACITY"), []) : [];
            bAlpha = opacity.Length > 0 ? (byte)((ulong)opacity[0] >> 24) : (byte)255;
            return true;
        }
    }
}
