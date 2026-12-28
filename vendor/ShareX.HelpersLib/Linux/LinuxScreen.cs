// ShareX Linux: screen capture through X11 or the desktop portal. GPL-3.0-or-later.
#nullable enable
using SkiaSharp;
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ShareX.HelpersLib;

public static class LinuxScreen
{
    /// <summary>Captures physical desktop pixels. Returns null when the user declines the portal request.</summary>
    public static SKBitmap? Capture(Rectangle area)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;
        return X11.IsWaylandSession ? CapturePortal(area) : CaptureX11(area);
    }

    /// <summary>The desktop's own picker. Wayland does not let an application find or read other windows itself.</summary>
    public static SKBitmap? CaptureInteractive()
    {
        byte[]? png = Task.Run(() => LinuxPortal.ScreenshotAsync(true)).GetAwaiter().GetResult();
        return png == null ? null : Decode(png);
    }

    private static SKBitmap Decode(byte[] png) =>
        SKBitmap.Decode(png, SKBitmap.DecodeBounds(png).WithColorType(SKColorType.Bgra8888).WithAlphaType(SKAlphaType.Unpremul))
        ?? throw new InvalidOperationException("The desktop portal returned an unreadable screenshot.");

    private static SKBitmap? CapturePortal(Rectangle area)
    {
        // Callers may hold the UI thread, so the request must not resume on it.
        byte[]? png = Task.Run(() => LinuxPortal.ScreenshotAsync(false)).GetAwaiter().GetResult();
        if (png == null) return null;
        using SKBitmap desktop = Decode(png);
        Rectangle bounds = CaptureHelpers.GetScreenBounds();
        return Crop(desktop, bounds, area);
    }

    /// <summary>Maps desktop coordinates onto a portal image, whose scale can differ from XWayland's under fractional scaling.</summary>
    public static SKBitmap Crop(SKBitmap desktop, Rectangle bounds, Rectangle area)
    {
        float sx = (float)desktop.Width / bounds.Width, sy = (float)desktop.Height / bounds.Height;
        SKRect source = SKRect.Create((area.X - bounds.X) * sx, (area.Y - bounds.Y) * sy, area.Width * sx, area.Height * sy);
        SKBitmap result = new(new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using SKCanvas canvas = new(result);
        canvas.Clear(SKColors.Black);
        using SKImage image = SKImage.FromBitmap(desktop);
        SKSamplingOptions sampling = sx == 1 && sy == 1 ? new(SKFilterMode.Nearest) : new(SKFilterMode.Linear, SKMipmapMode.Linear);
        canvas.DrawImage(image, source, SKRect.Create(area.Width, area.Height), sampling);
        return result;
    }

    private static unsafe SKBitmap? CaptureX11(Rectangle area) => X11.Use<SKBitmap?>((d, root) =>
    {
        Rectangle screen = X11.GetBounds(d, root, root);
        Rectangle visible = Rectangle.Intersect(area, screen);
        if (visible.IsEmpty) return null;
        nint image = X11.XGetImage(d, root, visible.X, visible.Y, (uint)visible.Width, (uint)visible.Height, nuint.MaxValue, 2);
        if (image == 0) throw new InvalidOperationException("The X server refused the screenshot.");
        try
        {
            XImage header = Marshal.PtrToStructure<XImage>(image);
            if (header.BitsPerPixel != 32 || header.ByteOrder != 0 || header.RedMask != 0xFF0000 || header.BlueMask != 0xFF)
                throw new NotSupportedException($"Unsupported X11 pixel format ({header.BitsPerPixel} bpp).");
            SKBitmap result = new(new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            result.Erase(SKColors.Black);
            byte* target = (byte*)result.GetPixels() + (visible.Y - area.Y) * (nint)result.RowBytes + (visible.X - area.X) * 4;
            for (int y = 0; y < visible.Height; y++)
            {
                ReadOnlySpan<uint> from = new((byte*)header.Data + y * (nint)header.BytesPerLine, visible.Width);
                Span<uint> to = new(target + y * (nint)result.RowBytes, visible.Width);
                for (int x = 0; x < from.Length; x++) to[x] = from[x] | 0xFF000000;
            }
            result.NotifyPixelsChanged();
            return result;
        }
        finally { X11.XDestroyImage(image); }
    }, null);

    /// <summary>The visible pointer image and hotspot, or null. Wayland does not expose the pointer to applications.</summary>
    public static unsafe (SKBitmap Image, Point Position, Point Hotspot)? GetCursor()
    {
        if (X11.IsWaylandSession) return null;
        return X11.Use<(SKBitmap, Point, Point)?>((d, _) =>
        {
            nint data;
            try { data = XFixesGetCursorImage(d); }
            catch (DllNotFoundException) { return null; }
            if (data == 0) return null;
            try
            {
                XFixesCursorImage cursor = Marshal.PtrToStructure<XFixesCursorImage>(data);
                if (cursor.Width == 0 || cursor.Height == 0) return null;
                SKBitmap image = new(new SKImageInfo(cursor.Width, cursor.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                // Xlib widens every ARGB pixel to an unsigned long.
                nuint* from = (nuint*)cursor.Pixels;
                uint* to = (uint*)image.GetPixels();
                for (int i = 0; i < cursor.Width * cursor.Height; i++) to[i] = (uint)from[i];
                image.NotifyPixelsChanged();
                return (image, new Point(cursor.X, cursor.Y), new Point(cursor.HotX, cursor.HotY));
            }
            finally { X11.XFree(data); }
        }, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XImage
    {
        public int Width, Height, XOffset, Format; public nint Data; public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
        public nuint RedMask, GreenMask, BlueMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XFixesCursorImage
    {
        public short X, Y; public ushort Width, Height, HotX, HotY; public nuint Serial; public nint Pixels, Atom, Name;
    }

    [DllImport("libXfixes.so.3")] private static extern nint XFixesGetCursorImage(nint display);
}
