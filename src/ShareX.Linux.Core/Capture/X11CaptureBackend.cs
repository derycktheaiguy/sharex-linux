using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

/// <summary>
/// Direct X11 root-window capture for fullscreen shots. It is only selected on an X11 session;
/// on Wayland the X root window does not contain native Wayland windows, so the portal is used.
/// </summary>
public sealed class X11CaptureBackend : ICaptureBackend
{
    private const int ZPixmap = 2;
    private const ulong AllPlanes = ~0UL;

    public string Name => "x11";

    public static bool IsApplicable() =>
        OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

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
        IntPtr display = XOpenDisplay(null);
        if (display == IntPtr.Zero)
        {
            throw new CaptureUnavailableException("The X11 display could not be opened.");
        }

        IntPtr image = IntPtr.Zero;
        try
        {
            int width = XDisplayWidth(display, 0);
            int height = XDisplayHeight(display, 0);
            if (width <= 0 || height <= 0 || width > 20000 || height > 20000)
            {
                throw new CaptureUnavailableException("The X11 display reported an invalid size.");
            }

            IntPtr root = XDefaultRootWindow(display);
            image = XGetImage(display, root, 0, 0, (uint)width, (uint)height, AllPlanes, ZPixmap);
            if (image == IntPtr.Zero)
            {
                throw new CaptureUnavailableException("The X11 server refused the screenshot.");
            }

            XImageHeader header = Marshal.PtrToStructure<XImageHeader>(image);
            byte[] rgba = ConvertToRgba(image, header);
            using var bitmap = new SKBitmap(new SKImageInfo(header.Width, header.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
            using SKImage encoded = SKImage.FromBitmap(bitmap);
            using SKData data = encoded.Encode(SKEncodedImageFormat.Png, 100);

            string path = Path.Combine(Path.GetTempPath(), "sharex-x11-" + Guid.NewGuid().ToString("N") + ".png");
            AtomicFile.WriteAllBytes(path, data.ToArray(), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return path;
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

    private static byte[] ConvertToRgba(IntPtr image, XImageHeader header)
    {
        if (header.BitsPerPixel is not (16 or 24 or 32) ||
            header.BytesPerLine <= 0 ||
            header.Width <= 0 ||
            header.Height <= 0 ||
            header.Width > 20000 ||
            header.Height > 20000 ||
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

    [DllImport("libX11.so.6", EntryPoint = "XDisplayWidth")]
    private static extern int XDisplayWidth(IntPtr display, int screen);

    [DllImport("libX11.so.6", EntryPoint = "XDisplayHeight")]
    private static extern int XDisplayHeight(IntPtr display, int screen);

    [DllImport("libX11.so.6", EntryPoint = "XGetImage")]
    private static extern IntPtr XGetImage(IntPtr display, IntPtr drawable, int x, int y, uint width, uint height, ulong planeMask, int format);

    [DllImport("libX11.so.6", EntryPoint = "XDestroyImage")]
    private static extern int XDestroyImage(IntPtr image);
}
