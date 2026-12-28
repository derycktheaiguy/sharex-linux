using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

/// <summary>
/// Direct X11 root-window capture for fullscreen shots. It is only selected on an X11 session;
/// on Wayland the X root window does not contain native Wayland windows, so the portal is used.
/// </summary>
public sealed partial class X11CaptureBackend : ICaptureBackend
{
    private const int ZPixmap = 2;
    private const ulong AllPlanes = ~0UL;
    private const int MaxRootDimension = 20_000;

    public string Name => "x11";

    public static bool IsApplicable() =>
        OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public static string? ScrollingUnavailableReason =>
        LocalNativeDisplay() is null ? "Scrolling capture requires a local, native X11 session." : null;

    private static string? LocalNativeDisplay() => LocalScrollingDisplay(OperatingSystem.IsLinux(),
        Environment.GetEnvironmentVariable("DISPLAY"), Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("WAYLAND_SOCKET"));

    internal static string? LocalScrollingDisplay(bool linux, string? display, string? sessionType,
        string? waylandDisplay, string? waylandSocket)
    {
        if (!linux || !string.IsNullOrWhiteSpace(waylandDisplay) || !string.IsNullOrWhiteSpace(waylandSocket) ||
            string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Match match = Regex.Match(display ?? "", @"\A(?:unix/?)?(:[0-9]+(?:\.[0-9]+)?)\z");
        return match.Success ? "unix/" + match.Groups[1].Value : null;
    }

    /// <summary>Returns a caller-owned bitmap, without writing a screenshot to disk.</summary>
    public static SKBitmap CaptureScrollingPixels(SKRectI? region = null, SKSizeI? expectedScreen = null)
    {
        string display = LocalNativeDisplay() ??
            throw new CaptureUnavailableException("Scrolling capture requires a local, native X11 session.");
        return CapturePixels(display, region, expectedScreen,
            region is null ? ScrollingStitcher.MaxOutputPixels : ScrollingStitcher.MaxViewportPixels);
    }

    public Task<string> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default)
    {
        if (mode != CaptureMode.Fullscreen)
        {
            throw new CaptureUnavailableException("Direct X11 capture only supports fullscreen.");
        }

        return Task.Run(() => CaptureRoot(), cancellationToken);
    }

    private static string CaptureRoot()
    {
        using SKBitmap bitmap = CapturePixels(null, null, null, MaxRootDimension * MaxRootDimension);
        return StagePng(bitmap);
    }

    /// <summary>Captures a fixed root-relative rectangle and stages it as a PNG.</summary>
    public static string CaptureRegionPng(SKRectI region)
    {
        string display = LocalNativeDisplay() ??
            throw new CaptureUnavailableException("Region capture requires a local, native X11 session.");
        using SKBitmap bitmap = CapturePixels(display, region, null, MaxRootDimension * MaxRootDimension);
        return StagePng(bitmap);
    }

    private static string StagePng(SKBitmap bitmap)
    {
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100) ??
            throw new CaptureUnavailableException("Could not encode the X11 screenshot.");
        string privateDir = Path.Combine(Path.GetTempPath(), "sharex-x11-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(privateDir);
        }
        else
        {
            Directory.CreateDirectory(privateDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string path = Path.Combine(privateDir, "capture.png");
        try
        {
            AtomicFile.WriteAllBytes(path, data.ToArray(), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return path;
        }
        catch
        {
            CaptureLibrary.TryDeleteTemporarySource(path);
            throw;
        }
    }

    private static SKBitmap CapturePixels(string? localDisplay, SKRectI? region, SKSizeI? expectedScreen, int maxPixels,
        Func<IntPtr, IntPtr, int, int, SKRectI>? resolveMonitor = null)
    {
        IntPtr display = XOpenDisplay(localDisplay);
        if (display == IntPtr.Zero)
        {
            throw new CaptureUnavailableException("The X11 display could not be opened.");
        }

        IntPtr image = IntPtr.Zero;
        try
        {
            if (localDisplay is not null && IsXWayland(display))
            {
                throw new CaptureUnavailableException("This capture requires native X11 and is not supported through XWayland.");
            }

            IntPtr root = XDefaultRootWindow(display);
            // Keep the root geometry stable between validation and the XGetImage request.
            // Release the server before touching or converting any local pixel data.
            XGrabServer(display);
            SKRectI bounds;
            try
            {
                (int width, int height) = ReadRootSize(display, root);

                if (expectedScreen is { } expected && (width != expected.Width || height != expected.Height))
                {
                    throw new CaptureUnavailableException("The screen size changed. Start a new scrolling capture.");
                }

                bounds = resolveMonitor?.Invoke(display, root, width, height) ?? region ?? new SKRectI(0, 0, width, height);
                if (!FitsWithin(bounds, width, height, maxPixels))
                {
                    throw new CaptureUnavailableException("The X11 capture area is outside the display or exceeds the pixel limit.");
                }

                image = XGetImage(display, root, bounds.Left, bounds.Top, (uint)bounds.Width, (uint)bounds.Height, AllPlanes, ZPixmap);
            }
            finally
            {
                XUngrabServer(display);
                XFlush(display);
            }

            if (image == IntPtr.Zero)
            {
                throw new CaptureUnavailableException("The X11 server refused the screenshot.");
            }

            XImageHeader header = Marshal.PtrToStructure<XImageHeader>(image);
            if (header.Width != bounds.Width || header.Height != bounds.Height)
            {
                throw new CaptureUnavailableException("The X11 image geometry is invalid.");
            }
            byte[] rgba = ConvertToRgba(header);
            var bitmap = new SKBitmap(new SKImageInfo(header.Width, header.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            if (bitmap.GetPixels() == IntPtr.Zero)
            {
                bitmap.Dispose();
                throw new CaptureUnavailableException("Could not allocate the X11 capture buffer.");
            }
            Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
            return bitmap;
        }
        finally
        {
            if (image != IntPtr.Zero)
            {
                XDestroyImage(image);
            }

            XCloseDisplay(display);
        }
    }

    private static (int Width, int Height) ReadRootSize(IntPtr display, IntPtr root)
    {
        if (XGetGeometry(display, root, out _, out _, out _, out int width, out int height, out _, out _) == 0 ||
            width <= 0 || height <= 0 || width > MaxRootDimension || height > MaxRootDimension)
        {
            throw new CaptureUnavailableException("The X11 display reported an invalid size.");
        }

        return (width, height);
    }

    internal static bool FitsWithin(SKRectI region, int width, int height, int maxPixels) =>
        region.Left >= 0 && region.Top >= 0 && region.Right <= width && region.Bottom <= height &&
        region.Right > region.Left && region.Bottom > region.Top && (long)region.Width * region.Height <= maxPixels;

    private static byte[] ConvertToRgba(XImageHeader header)
    {
        if (header.BitsPerPixel is not (16 or 24 or 32) ||
            header.BytesPerLine <= 0 ||
            header.Width <= 0 ||
            header.Height <= 0 ||
            header.Data == IntPtr.Zero)
        {
            throw new CaptureUnavailableException("Unsupported X11 pixel format.");
        }

        int bytesPerPixel = header.BitsPerPixel / 8;
        long pixels = (long)header.Width * header.Height;
        long totalBytes = pixels * 4;
        long rowMinimum = (long)header.Width * bytesPerPixel;
        long imageBytes = (long)header.BytesPerLine * header.Height;
        if (rowMinimum > header.BytesPerLine ||
            totalBytes > int.MaxValue ||
            imageBytes > int.MaxValue ||
            header.BytesPerLine > 1_000_000)
        {
            throw new CaptureUnavailableException("The X11 image geometry is invalid.");
        }

        byte[] output = new byte[(int)totalBytes];
        byte[] row = new byte[header.BytesPerLine];
        bool lsb = header.ByteOrder == 0;

        for (int y = 0; y < header.Height; y++)
        {
            int rowOffset = checked(y * header.BytesPerLine);
            Marshal.Copy(IntPtr.Add(header.Data, rowOffset), row, 0, header.BytesPerLine);
            for (int x = 0; x < header.Width; x++)
            {
                int offset = x * bytesPerPixel;
                uint pixel;
                if (bytesPerPixel == 4)
                {
                    pixel = BitConverter.ToUInt32(row, offset);
                }
                else if (bytesPerPixel == 3)
                {
                    pixel = lsb
                        ? (uint)(row[offset] | row[offset + 1] << 8 | row[offset + 2] << 16)
                        : (uint)(row[offset] << 16 | row[offset + 1] << 8 | row[offset + 2]);
                }
                else
                {
                    pixel = lsb
                        ? (uint)(row[offset] | row[offset + 1] << 8)
                        : (uint)(row[offset] << 8 | row[offset + 1]);
                }

                (byte r, byte g, byte b) = Extract(pixel, header);
                int target = checked((int)(((long)y * header.Width + x) * 4));
                output[target] = r;
                output[target + 1] = g;
                output[target + 2] = b;
                output[target + 3] = 255;
            }
        }

        return output;
    }

    private static (byte R, byte G, byte B) Extract(uint pixel, XImageHeader header)
    {
        if (header.RedMask == 0 || header.GreenMask == 0 || header.BlueMask == 0)
        {
            return ((byte)((pixel >> 16) & 0xFF), (byte)((pixel >> 8) & 0xFF), (byte)(pixel & 0xFF));
        }

        return (Scale(pixel, header.RedMask), Scale(pixel, header.GreenMask), Scale(pixel, header.BlueMask));
    }

    private static byte Scale(uint pixel, ulong mask)
    {
        int shift = BitOperations.TrailingZeroCount(mask);
        ulong max = mask >> shift;
        if (max == 0)
        {
            return 0;
        }

        ulong value = (pixel & mask) >> shift;
        return (byte)((value * 255) / max);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XImageHeader
    {
        public int Width;
        public int Height;
        public int XOffset;
        public int Format;
        public IntPtr Data;
        public int ByteOrder;
        public int BitmapUnit;
        public int BitmapBitOrder;
        public int BitmapPad;
        public int Depth;
        public int BytesPerLine;
        public int BitsPerPixel;
        public ulong RedMask;
        public ulong GreenMask;
        public ulong BlueMask;
        public IntPtr Obdata;
        public IntPtr Funcs;
    }

    [DllImport("libX11.so.6", EntryPoint = "XOpenDisplay")]
    private static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport("libX11.so.6", EntryPoint = "XCloseDisplay")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6", EntryPoint = "XDefaultRootWindow")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    internal static bool IsXWayland(IntPtr display) => XQueryExtension(display, "XWAYLAND", out _, out _, out _) != 0;

    [DllImport("libX11.so.6")]
    private static extern int XQueryExtension(IntPtr display, string name, out int opcode, out int firstEvent, out int firstError);

    [DllImport("libX11.so.6")]
    private static extern int XGetGeometry(IntPtr display, IntPtr drawable, out IntPtr root, out int x, out int y,
        out int width, out int height, out uint borderWidth, out uint depth);

    [DllImport("libX11.so.6")]
    private static extern int XGrabServer(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XUngrabServer(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libX11.so.6", EntryPoint = "XGetImage")]
    private static extern IntPtr XGetImage(IntPtr display, IntPtr drawable, int x, int y, uint width, uint height, ulong planeMask, int format);

    [DllImport("libX11.so.6", EntryPoint = "XDestroyImage")]
    private static extern int XDestroyImage(IntPtr image);
}
