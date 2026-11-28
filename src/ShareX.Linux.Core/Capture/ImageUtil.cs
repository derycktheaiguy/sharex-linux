using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

public static class ImageUtil
{
    public static (int Width, int Height) ReadDimensions(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using SKBitmap? bitmap = SKBitmap.Decode(stream);
        if (bitmap is null)
        {
            throw new InvalidDataException("The captured file is not a readable image.");
        }

        return (bitmap.Width, bitmap.Height);
    }

    public static bool IsReadableImage(string path)
    {
        try
        {
            (int width, int height) = ReadDimensions(path);
            return width > 0 && height > 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static byte[] EncodePng(SKBitmap bitmap)
    {
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] EncodeForPath(SKBitmap bitmap, string path)
    {
        SKEncodedImageFormat format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
            ".webp" => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png,
        };
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(format, format == SKEncodedImageFormat.Png ? 100 : 92);
        return data.ToArray();
    }
}
