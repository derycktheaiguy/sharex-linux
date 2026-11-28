using System.Reflection;
using System.Runtime.InteropServices;
using ShareX.Linux.Core.Capture;

namespace ShareX.Linux.Core.Tests;

/// <summary>
/// Exercises the pure pixel-conversion helpers inside <see cref="X11CaptureBackend"/> through
/// reflection. The P/Invoke display path is guarded and covered by the self-test instead.
/// </summary>
public sealed class X11PixelConversionTests
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly Type BackendType = typeof(X11CaptureBackend);
    private static readonly Type HeaderType = BackendType.GetNestedType("XImageHeader", BindingFlags.NonPublic)!;

    [Fact]
    public void SixteenBitMasksScaleToFullByteRange()
    {
        const ulong red = 0xF800;
        const ulong green = 0x07E0;
        const ulong blue = 0x001F;

        Assert.Equal(255, InvokeScale(0xF800, red));
        Assert.Equal(0, InvokeScale(0x0000, red));
        Assert.Equal(131, InvokeScale(0x8000, red)); // 16 of 31 -> 16*255/31
        Assert.Equal(255, InvokeScale(0x07E0, green));
        Assert.Equal(64, InvokeScale(0x0200, green)); // 16 of 63 -> 16*255/63
        Assert.Equal(255, InvokeScale(0x001F, blue));
        Assert.Equal(8, InvokeScale(0x0001, blue)); // 1 of 31 -> 255/31
    }

    [Fact]
    public void ConvertsTwentyFourAndThirtyTwoBitRowsWithStrideAndByteOrder()
    {
        // 24 bpp, little-endian server bytes for pixel value 0x112233, padded stride.
        RunConvert(
            data: [0x33, 0x22, 0x11, 0x00, 0x00, 0x00, 0x00, 0x00],
            width: 1,
            height: 1,
            bytesPerLine: 8,
            bitsPerPixel: 24,
            byteOrder: 0,
            expected: [0x11, 0x22, 0x33, 0xFF]);

        // 24 bpp, big-endian server bytes for pixel value 0x112233.
        RunConvert(
            data: [0x11, 0x22, 0x33, 0x00],
            width: 1,
            height: 1,
            bytesPerLine: 4,
            bitsPerPixel: 24,
            byteOrder: 1,
            expected: [0x11, 0x22, 0x33, 0xFF]);

        // 32 bpp, little-endian bytes for pixel value 0x00112233.
        RunConvert(
            data: [0x33, 0x22, 0x11, 0x00],
            width: 1,
            height: 1,
            bytesPerLine: 4,
            bitsPerPixel: 32,
            byteOrder: 0,
            expected: [0x11, 0x22, 0x33, 0xFF]);
    }

    [Fact]
    public void RejectsInvalidGeometryAndPixelFormatBeforeAllocating()
    {
        AssertUnsupported(width: 0, height: 1, bytesPerLine: 4, bitsPerPixel: 24);
        AssertUnsupported(width: 1, height: 0, bytesPerLine: 4, bitsPerPixel: 24);
        AssertUnsupported(width: 1, height: 1, bytesPerLine: 0, bitsPerPixel: 24);
        AssertUnsupported(width: 1, height: 1, bytesPerLine: 4, bitsPerPixel: 8);
    }

    private static void RunConvert(
        byte[] data,
        int width,
        int height,
        int bytesPerLine,
        int bitsPerPixel,
        int byteOrder,
        byte[] expected)
    {
        IntPtr buffer = Marshal.AllocHGlobal(Math.Max(data.Length, 1));
        try
        {
            Marshal.Copy(data, 0, buffer, data.Length);
            object header = NewHeader(width, height, bytesPerLine, bitsPerPixel, byteOrder, buffer);
            byte[] actual = (byte[])BackendType
                .GetMethod("ConvertToRgba", PrivateStatic)!
                .Invoke(null, [buffer, header])!;
            Assert.Equal(expected, actual);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void AssertUnsupported(int width, int height, int bytesPerLine, int bitsPerPixel)
    {
        object header = NewHeader(width, height, bytesPerLine, bitsPerPixel, 0, IntPtr.Zero);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
            BackendType.GetMethod("ConvertToRgba", PrivateStatic)!.Invoke(null, [IntPtr.Zero, header]));
        Assert.IsType<CaptureUnavailableException>(exception.InnerException);
    }

    private static byte InvokeScale(uint pixel, ulong mask) =>
        (byte)BackendType.GetMethod("Scale", PrivateStatic)!.Invoke(null, [pixel, mask])!;

    private static object NewHeader(
        int width,
        int height,
        int bytesPerLine,
        int bitsPerPixel,
        int byteOrder,
        IntPtr data)
    {
        object header = Activator.CreateInstance(HeaderType)!;
        SetField(header, "Width", width);
        SetField(header, "Height", height);
        SetField(header, "Data", data);
        SetField(header, "ByteOrder", byteOrder);
        SetField(header, "BytesPerLine", bytesPerLine);
        SetField(header, "BitsPerPixel", bitsPerPixel);
        SetField(header, "RedMask", 0x00FF0000UL);
        SetField(header, "GreenMask", 0x0000FF00UL);
        SetField(header, "BlueMask", 0x000000FFUL);
        return header;
    }

    private static void SetField(object header, string name, object value) =>
        HeaderType.GetField(name)!.SetValue(header, value);
}
