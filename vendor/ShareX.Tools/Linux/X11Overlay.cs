// ShareX Linux: a click-through window with per-pixel alpha, used like a Win32 layered window. GPL-3.0-or-later.
using ShareX.HelpersLib;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

internal sealed unsafe class X11Overlay : IDisposable
{
    private const int ShapeBounding = 0, ShapeInput = 2;
    private readonly nint _visual;
    private nint _window, _colormap, _gc;
    private nint _pixels;
    private int _stride, _rows;
    private bool _visible;

    public nint Window => _window;

    public X11Overlay(string title)
    {
        (_window, _colormap, _gc, _visual) = X11.Use((d, root) =>
        {
            if (XMatchVisualInfo(d, XDefaultScreen(d), 32, 4, out VisualInfo visual) == 0) return default; // TrueColor
            nint colormap = XCreateColormap(d, root, visual.Visual, 0);
            WindowAttributes attributes = new() { BitGravity = 1, OverrideRedirect = 1, Colormap = colormap };
            // CWBackPixel | CWBorderPixel | CWBitGravity | CWOverrideRedirect | CWColormap
            nint window = XCreateWindow(d, root, 0, 0, 1, 1, 0, 32, 1, visual.Visual, 2 | 8 | 16 | 512 | 8192, ref attributes);
            XStoreName(d, window, title);
            // An empty input region sends every click to the window below.
            XShapeCombineRectangles(d, window, ShapeInput, 0, 0, null, 0, 0, 0);
            return (window, colormap, XCreateGC(d, window, 0, 0), visual.Visual);
        }, default);
        if (_window == 0) throw new PlatformNotSupportedException("The X server does not support transparent windows.");
    }

    /// <summary>Returns a zeroed premultiplied BGRA buffer that stays valid until the next call or Dispose.</summary>
    public nint Allocate(int width, int height)
    {
        NativeMemory.Free((void*)_pixels);
        _stride = width * 4;
        _rows = height;
        return _pixels = (nint)NativeMemory.AllocZeroed((nuint)(_stride * height));
    }

    public void Show(Rectangle bounds)
    {
        if (_pixels == 0 || bounds.Width * 4 > _stride || bounds.Height > _rows) throw new ArgumentOutOfRangeException(nameof(bounds));
        X11.Use((d, root) =>
        {
            if (XGetSelectionOwner(d, X11.Atom(d, "_NET_WM_CM_S" + XDefaultScreen(d))) == 0) ShapeWithoutCompositor(d, bounds.Size);
            else XShapeCombineMask(d, _window, ShapeBounding, 0, 0, 0, 0);

            X11.XMoveResizeWindow(d, _window, bounds.X, bounds.Y, (uint)bounds.Width, (uint)bounds.Height);
            if (!_visible) X11.XMapWindow(d, _window);
            X11.XRaiseWindow(d, _window);
            nint image = XCreateImage(d, _visual, 32, 2, 0, _pixels, (uint)bounds.Width, (uint)bounds.Height, 32, _stride); // ZPixmap
            if (image == 0) return false;
            XPutImage(d, _window, _gc, image, 0, 0, 0, 0, (uint)bounds.Width, (uint)bounds.Height);
            // XDestroyImage would free our buffer. XImage.data follows four ints.
            Marshal.WriteIntPtr(image, 16, 0);
            X11.XDestroyImage(image);
            return true;
        }, false);
        _visible = true;
    }

    // Without a compositor alpha is ignored, so cut the window to the visible pixels and draw them opaque.
    private void ShapeWithoutCompositor(nint d, Size size)
    {
        List<XRectangle> spans = [];
        for (int y = 0; y < size.Height; y++)
        {
            uint* row = (uint*)(_pixels + y * _stride);
            for (int x = 0; x < size.Width; x++)
            {
                int start = x;
                for (; x < size.Width && row[x] >> 24 >= 64; x++) row[x] = Opaque(row[x]);
                if (x > start) spans.Add(new() { X = (short)start, Y = (short)y, Width = (ushort)(x - start), Height = 1 });
            }
        }
        fixed (XRectangle* rectangles = CollectionsMarshal.AsSpan(spans))
            XShapeCombineRectangles(d, _window, ShapeBounding, 0, 0, rectangles, spans.Count, 0, 0);
    }

    internal static uint Opaque(uint pixel)
    {
        uint alpha = pixel >> 24;
        if (alpha is 0 or 255) return pixel;
        uint Channel(int shift) => Math.Min(255, (pixel >> shift & 255) * 255 / alpha) << shift;
        return 0xFF000000 | Channel(16) | Channel(8) | Channel(0);
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        X11.Use((d, _) => X11.XUnmapWindow(d, _window), 0);
    }

    public void Dispose()
    {
        if (_window != 0)
        {
            X11.Use((d, _) =>
            {
                XFreeGC(d, _gc);
                XDestroyWindow(d, _window);
                return XFreeColormap(d, _colormap);
            }, 0);
            _window = 0;
        }
        NativeMemory.Free((void*)_pixels);
        _pixels = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle { public short X, Y; public ushort Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct VisualInfo
    {
        public nint Visual; public nuint Id; public int Screen, Depth, Class; public nuint Red, Green, Blue; public int ColormapSize, BitsPerRgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowAttributes
    {
        public nint BackgroundPixmap; public nuint BackgroundPixel; public nint BorderPixmap; public nuint BorderPixel;
        public int BitGravity, WinGravity, BackingStore; public nuint BackingPlanes, BackingPixel; public int SaveUnder;
        public nint EventMask, DoNotPropagate; public int OverrideRedirect; public nint Colormap, Cursor;
    }

    private const string Lib = "libX11.so.6", Ext = "libXext.so.6";
    [DllImport(Lib)] private static extern int XDefaultScreen(nint d);
    [DllImport(Lib)] private static extern int XMatchVisualInfo(nint d, int screen, int depth, int kind, out VisualInfo info);
    [DllImport(Lib)] private static extern nint XCreateColormap(nint d, nint window, nint visual, int allocate);
    [DllImport(Lib)] private static extern int XFreeColormap(nint d, nint colormap);
    [DllImport(Lib)] private static extern nint XCreateWindow(nint d, nint parent, int x, int y, uint width, uint height, uint border, int depth,
        uint kind, nint visual, nuint mask, ref WindowAttributes attributes);
    [DllImport(Lib)] private static extern int XDestroyWindow(nint d, nint window);
    [DllImport(Lib)] private static extern int XStoreName(nint d, nint window, string name);
    [DllImport(Lib)] private static extern nint XCreateGC(nint d, nint drawable, nuint mask, nint values);
    [DllImport(Lib)] private static extern int XFreeGC(nint d, nint gc);
    [DllImport(Lib)] private static extern nint XGetSelectionOwner(nint d, nint selection);
    [DllImport(Lib)] private static extern nint XCreateImage(nint d, nint visual, uint depth, int format, int offset, nint data, uint width, uint height, int pad, int stride);
    [DllImport(Lib)] private static extern int XPutImage(nint d, nint drawable, nint gc, nint image, int sx, int sy, int x, int y, uint width, uint height);
    [DllImport(Ext)] private static extern void XShapeCombineMask(nint d, nint window, int kind, int x, int y, nint mask, int operation);
    [DllImport(Ext)] private static extern void XShapeCombineRectangles(nint d, nint window, int kind, int x, int y, XRectangle* rectangles, int count, int operation, int ordering);
}
