using SkiaSharp;

namespace ShareX.Linux.Core.Tools;

/// <summary>Screen color sampling over an already-captured frame.</summary>
public static class ColorTools
{
    public sealed record ColorSample(byte R, byte G, byte B, byte A, string Hex);

    public static ColorSample Sample(SKBitmap bitmap, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Coordinates are outside the image.");
        }

        SKColor color = bitmap.GetPixel(x, y);
        return new ColorSample(color.Red, color.Green, color.Blue, color.Alpha,
            $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}");
    }

    public static ColorSample SampleFile(string imagePath, int x, int y)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("Image to sample does not exist.", imagePath);
        }

        using FileStream stream = File.OpenRead(imagePath);
        using SKBitmap bitmap = SKBitmap.Decode(stream)
            ?? throw new InvalidDataException("The image could not be decoded.");
        return Sample(bitmap, x, y);
    }
}
