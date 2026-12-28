using System.Net;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace ShareX.Linux.Core.Tools;

/// <summary>ShareX-style file and image utilities: hash, format conversion, resize.</summary>
public static class FileTools
{
    public sealed record HashResult(string Sha256, string Sha1, string Md5, long SizeBytes);

    public sealed record ImageCompareResult(int Width, int Height, int TotalPixels, int DiffPixels, double DiffPercent);

    public sealed record ImageMetadata(int Width, int Height, string Format, string ColorType, bool HasAlpha, long SizeBytes);

    public sealed record ImageAnalysis(int Width, int Height, long TotalPixels, string AverageHex,
        double AverageLuma, double MinLuma, double MaxLuma, long TransparentPixels);

    public static HashResult ComputeHashes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("File to hash does not exist.", path);
        }

        using FileStream stream = File.OpenRead(path);
        long size = stream.Length;
        byte[] sha256 = SHA256.HashData(stream);
        stream.Position = 0;
        byte[] sha1 = SHA1.HashData(stream);
        stream.Position = 0;
        byte[] md5 = MD5.HashData(stream);
        return new HashResult(Convert.ToHexString(sha256).ToLowerInvariant(),
            Convert.ToHexString(sha1).ToLowerInvariant(),
            Convert.ToHexString(md5).ToLowerInvariant(), size);
    }

    public static void ConvertImage(string sourcePath, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        using SKBitmap bitmap = Decode(sourcePath);
        Write(bitmap, destinationPath);
    }

    public static void ResizeImage(string sourcePath, string destinationPath, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (width <= 0 || height <= 0 || width > 20000 || height > 20000)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Resize dimensions must be between 1 and 20000.");
        }

        using SKBitmap source = Decode(sourcePath);
        using SKBitmap resized = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.Transparent);
            using SKPaint paint = new() { IsAntialias = true };
            canvas.DrawBitmap(source,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, width, height), paint);
            canvas.Flush();
        }

        Write(resized, destinationPath);
    }

    /// <summary>Fits the image inside a square bound without stretching, preserving aspect ratio.</summary>
    public static void ThumbnailImage(string sourcePath, string destinationPath, int maxDimension)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDimension, 0);
        using SKBitmap source = Decode(sourcePath);
        int largest = Math.Max(source.Width, source.Height);
        if (largest <= maxDimension)
        {
            Write(source, destinationPath);
            return;
        }

        double scale = (double)maxDimension / largest;
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using SKBitmap resized = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.Transparent);
            using SKPaint paint = new() { IsAntialias = true };
            canvas.DrawBitmap(source,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, width, height), paint);
            canvas.Flush();
        }

        Write(resized, destinationPath);
    }

    /// <summary>Rotates clockwise by 90, 180, or 270 degrees.</summary>
    public static void RotateImage(string sourcePath, string destinationPath, int degrees)
    {
        if (degrees is not (90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(nameof(degrees), "Rotation must be 90, 180, or 270 degrees.");
        }

        using SKBitmap source = Decode(sourcePath);
        bool swap = degrees is 90 or 270;
        int width = swap ? source.Height : source.Width;
        int height = swap ? source.Width : source.Height;
        using SKBitmap rotated = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(width / 2f, height / 2f);
            canvas.RotateDegrees(degrees);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);
            using SKPaint paint = new() { IsAntialias = true };
            canvas.DrawBitmap(source, 0, 0, paint);
            canvas.Flush();
        }

        Write(rotated, destinationPath);
    }

    public static void FlipImage(string sourcePath, string destinationPath, bool horizontal)
    {
        using SKBitmap source = Decode(sourcePath);
        using SKBitmap flipped = new(new SKImageInfo(source.Width, source.Height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(flipped))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(horizontal ? -1 : 1, horizontal ? 1 : -1, source.Width / 2f, source.Height / 2f);
            using SKPaint paint = new() { IsAntialias = true };
            canvas.DrawBitmap(source, 0, 0, paint);
            canvas.Flush();
        }

        Write(flipped, destinationPath);
    }

    public static void CropImage(string sourcePath, string destinationPath, int x, int y, int width, int height)
    {
        using SKBitmap source = Decode(sourcePath);
        int left = Math.Clamp(x, 0, source.Width - 1);
        int top = Math.Clamp(y, 0, source.Height - 1);
        int cropWidth = Math.Min(width, source.Width - left);
        int cropHeight = Math.Min(height, source.Height - top);
        if (cropWidth <= 0 || cropHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Crop rectangle must be inside the image.");
        }

        using SKBitmap cropped = new(new SKImageInfo(cropWidth, cropHeight, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(cropped))
        {
            canvas.DrawBitmap(source, new SKRect(left, top, left + cropWidth, top + cropHeight),
                new SKRect(0, 0, cropWidth, cropHeight));
            canvas.Flush();
        }

        Write(cropped, destinationPath);
    }

    /// <summary>Joins two or more images side by side (horizontal) or stacked (vertical).</summary>
    public static void CombineImages(IReadOnlyList<string> sourcePaths, string destinationPath, bool vertical)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        if (sourcePaths.Count < 2)
        {
            throw new ArgumentException("Combine needs at least two images.", nameof(sourcePaths));
        }

        var bitmaps = new List<SKBitmap>(sourcePaths.Count);
        try
        {
            foreach (string path in sourcePaths)
            {
                bitmaps.Add(Decode(path));
            }

            int totalWidth = vertical ? bitmaps.Max(b => b.Width) : bitmaps.Sum(b => b.Width);
            int totalHeight = vertical ? bitmaps.Sum(b => b.Height) : bitmaps.Max(b => b.Height);
            if ((long)totalWidth * totalHeight > 100_000_000)
            {
                throw new ArgumentOutOfRangeException(nameof(sourcePaths), "The combined image is too large.");
            }

            using var combined = new SKBitmap(new SKImageInfo(totalWidth, totalHeight,
                bitmaps[0].ColorType, bitmaps[0].AlphaType));
            using (var canvas = new SKCanvas(combined))
            {
                canvas.Clear(SKColors.Transparent);
                int offset = 0;
                foreach (SKBitmap bitmap in bitmaps)
                {
                    canvas.DrawBitmap(bitmap, vertical ? 0 : offset, vertical ? offset : 0);
                    offset += vertical ? bitmap.Height : bitmap.Width;
                }
                canvas.Flush();
            }

            Write(combined, destinationPath);
        }
        finally
        {
            foreach (SKBitmap bitmap in bitmaps)
            {
                bitmap.Dispose();
            }
        }
    }

    /// <summary>Splits an image into a rows × columns grid, returning the written tile paths.</summary>
    public static IReadOnlyList<string> SplitImage(string sourcePath, string destinationPath, int rows, int columns)
    {
        if (rows < 1 || columns < 1 || rows > 64 || columns > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "Split rows and columns must be between 1 and 64.");
        }

        using SKBitmap source = Decode(sourcePath);
        int tileWidth = (source.Width + columns - 1) / columns;
        int tileHeight = (source.Height + rows - 1) / rows;
        if (tileWidth < 1 || tileHeight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "The image is too small to split into that grid.");
        }

        string directory = Path.GetDirectoryName(destinationPath) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(destinationPath);
        string extension = Path.GetExtension(destinationPath);
        var outputs = new List<string>(rows * columns);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                int left = column * tileWidth;
                int top = row * tileHeight;
                int width = Math.Min(tileWidth, source.Width - left);
                int height = Math.Min(tileHeight, source.Height - top);
                if (width <= 0 || height <= 0)
                {
                    continue;
                }

                using var tile = new SKBitmap(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
                using (var canvas = new SKCanvas(tile))
                {
                    canvas.DrawBitmap(source,
                        new SKRect(left, top, left + width, top + height),
                        new SKRect(0, 0, width, height));
                    canvas.Flush();
                }

                string tilePath = Path.Combine(directory, $"{baseName}-r{row + 1}c{column + 1}{extension}");
                Write(tile, tilePath);
                outputs.Add(tilePath);
            }
        }

        return outputs;
    }

    /// <summary>Draws a text watermark in one of the image corners or the center.</summary>
    public static void WatermarkImage(string sourcePath, string destinationPath, string text,
        string position = "bottom-right", float opacity = 0.6f, SKColor? color = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (opacity is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), "Opacity must be between 0 and 1.");
        }

        using SKBitmap source = Decode(sourcePath);
        using var output = new SKBitmap(new SKImageInfo(source.Width, source.Height, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(output))
        {
            canvas.DrawBitmap(source, 0, 0);
            float fontSize = Math.Max(12f, Math.Min(source.Width, source.Height) / 18f);
            using var font = new SKFont(SKTypeface.Default, fontSize);
            SKColor baseColor = color ?? SKColors.White;
            using var paint = new SKPaint
            {
                Color = baseColor.WithAlpha((byte)Math.Round(opacity * 255)),
                IsAntialias = true,
            };
            float margin = fontSize * 0.5f;
            float textWidth = font.MeasureText(text);
            float textHeight = fontSize;
            float x;
            float y;
            switch (position)
            {
                case "top-left":
                    x = margin;
                    y = margin + textHeight;
                    break;
                case "top-right":
                    x = source.Width - textWidth - margin;
                    y = margin + textHeight;
                    break;
                case "bottom-left":
                    x = margin;
                    y = source.Height - margin;
                    break;
                case "center":
                    x = (source.Width - textWidth) / 2f;
                    y = (source.Height + textHeight) / 2f;
                    break;
                default:
                    x = source.Width - textWidth - margin;
                    y = source.Height - margin;
                    break;
            }

            canvas.DrawText(text, x, y, font, paint);
            canvas.Flush();
        }

        Write(output, destinationPath);
    }

    /// <summary>Adds a colored padding background and rounded corners around an image.</summary>
    public static void BeautifyImage(string sourcePath, string destinationPath, int padding = 24,
        int cornerRadius = 12, SKColor? background = null)
    {
        if (padding is < 0 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(padding), "Padding must be between 0 and 1000.");
        }

        if (cornerRadius is < 0 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(cornerRadius), "Corner radius must be between 0 and 1000.");
        }

        using SKBitmap source = Decode(sourcePath);
        int width = source.Width + padding * 2;
        int height = source.Height + padding * 2;
        if ((long)width * height > 100_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(padding), "The beautified image is too large.");
        }

        using var output = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(background ?? SKColors.White);
            var imageRect = new SKRect(padding, padding, padding + source.Width, padding + source.Height);
            float radius = Math.Min(cornerRadius, Math.Min(source.Width, source.Height) / 2f);
            using var clip = new SKPath();
            clip.AddRoundRect(imageRect, radius, radius);
            canvas.Save();
            canvas.ClipPath(clip, antialias: true);
            canvas.DrawBitmap(source, padding, padding);
            canvas.Restore();
            canvas.Flush();
        }

        Write(output, destinationPath);
    }


    /// <summary>Converts an image to a multi-size Windows icon (.ico), returning the written sizes.</summary>
    public static IReadOnlyList<int> ConvertToIcon(string sourcePath, string destinationPath, IReadOnlyList<int>? sizes = null)
    {
        int[] targetSizes = (sizes is { Count: > 0 } ? sizes : [16, 32, 48, 256]).ToArray();
        foreach (int size in targetSizes)
        {
            if (size < 1 || size > 256)
            {
                throw new ArgumentOutOfRangeException(nameof(sizes), "Icon sizes must be between 1 and 256.");
            }
        }

        using SKBitmap source = Decode(sourcePath);
        var pngImages = new List<(int Size, byte[] Data)>(targetSizes.Length);
        foreach (int size in targetSizes)
        {
            using var icon = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(icon))
            {
                canvas.Clear(SKColors.Transparent);
                using SKPaint paint = new() { IsAntialias = true };
                canvas.DrawBitmap(source,
                    new SKRect(0, 0, source.Width, source.Height),
                    new SKRect(0, 0, size, size), paint);
                canvas.Flush();
            }

            using SKImage image = SKImage.FromBitmap(icon);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100) ??
                throw new InvalidDataException("Could not encode the icon image.");
            pngImages.Add((size, data.ToArray()));
        }

        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0); // reserved
            writer.Write((ushort)1); // type: icon
            writer.Write((ushort)pngImages.Count);
            int offset = 6 + 16 * pngImages.Count;
            foreach ((int size, byte[] data) in pngImages)
            {
                byte dimension = (byte)(size == 256 ? 0 : size);
                writer.Write(dimension); // width
                writer.Write(dimension); // height
                writer.Write((byte)0); // color count
                writer.Write((byte)0); // reserved
                writer.Write((ushort)1); // planes
                writer.Write((ushort)32); // bit count
                writer.Write((uint)data.Length);
                writer.Write((uint)offset);
                offset += data.Length;
            }

            foreach ((int _, byte[] data) in pngImages)
            {
                writer.Write(data);
            }
        }

        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFile.WriteAllBytes(destinationPath, buffer.ToArray(), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return targetSizes;
    }

    /// <summary>Compares two images and optionally writes a red-highlighted diff image.</summary>
    public static ImageCompareResult CompareImages(string firstPath, string secondPath, string? diffOutputPath = null)
    {
        using SKBitmap first = Decode(firstPath);
        using SKBitmap second = Decode(secondPath);
        int width = Math.Max(first.Width, second.Width);
        int height = Math.Max(first.Height, second.Height);
        using var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        int diffPixels = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                SKColor a = x < first.Width && y < first.Height ? first.GetPixel(x, y) : SKColors.Transparent;
                SKColor b = x < second.Width && y < second.Height ? second.GetPixel(x, y) : SKColors.Transparent;
                bool same = a.Red == b.Red && a.Green == b.Green && a.Blue == b.Blue && a.Alpha == b.Alpha;
                if (same)
                {
                    result.SetPixel(x, y, new SKColor((byte)(a.Red / 4), (byte)(a.Green / 4), (byte)(a.Blue / 4)));
                }
                else
                {
                    diffPixels++;
                    result.SetPixel(x, y, new SKColor(255, 0, 0));
                }
            }
        }

        if (diffOutputPath is not null)
        {
            Write(result, diffOutputPath);
        }

        long total = (long)width * height;
        double percent = total == 0 ? 0 : diffPixels * 100.0 / total;
        return new ImageCompareResult(width, height, (int)total, diffPixels, percent);
    }

    /// <summary>Builds an HTML index page of images in a folder, returning the image count.</summary>
    public static int BuildIndexHtml(string folder, string outputPath, string? title = null)
    {
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException("Folder does not exist: " + folder);
        }

        string[] extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];
        List<string> files = Directory.EnumerateFiles(folder)
            .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        string heading = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : title;
        heading = WebUtility.HtmlEncode(heading);
        var builder = new StringBuilder();
        builder.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>")
            .Append(heading).Append("</title>")
            .Append("<style>body{font-family:sans-serif;background:#111;color:#eee;padding:16px}")
            .Append("img{max-width:240px;border:1px solid #333}figure{display:inline-block;margin:8px}")
            .Append("</style></head><body><h1>").Append(heading).Append("</h1><p>")
            .Append(files.Count).Append(" images</p>");
        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            string encodedName = WebUtility.HtmlEncode(name);
            string encodedSrc = Uri.EscapeDataString(name);
            builder.Append("<figure><img src=\"").Append(encodedSrc).Append("\" alt=\"")
                .Append(encodedName).Append("\"><figcaption>").Append(encodedName).Append("</figcaption></figure>");
        }

        builder.Append("</body></html>");
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFile.WriteAllBytes(outputPath, Encoding.UTF8.GetBytes(builder.ToString()),
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return files.Count;
    }

    /// <summary>Reads basic image metadata without decoding all pixels.</summary>
    public static ImageMetadata ReadMetadata(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Image does not exist.", sourcePath);
        }

        long size = new FileInfo(sourcePath).Length;
        using FileStream stream = File.OpenRead(sourcePath);
        using SKCodec codec = SKCodec.Create(stream) ?? throw new InvalidDataException("The image could not be decoded.");
        SKImageInfo info = codec.Info;
        return new ImageMetadata(info.Width, info.Height, codec.EncodedFormat.ToString(),
            info.ColorType.ToString(), info.AlphaType != SKAlphaType.Opaque, size);
    }

    /// <summary>Computes brightness and transparency statistics for an image.</summary>
    public static ImageAnalysis AnalyzeImage(string sourcePath)
    {
        using SKBitmap bitmap = Decode(sourcePath);
        long total = (long)bitmap.Width * bitmap.Height;
        if (total <= 0)
        {
            throw new InvalidDataException("The image has no pixels.");
        }

        long sumR = 0;
        long sumG = 0;
        long sumB = 0;
        double sumLuma = 0;
        double minLuma = 255;
        double maxLuma = 0;
        long transparent = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                SKColor c = bitmap.GetPixel(x, y);
                sumR += c.Red;
                sumG += c.Green;
                sumB += c.Blue;
                double luma = 0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue;
                sumLuma += luma;
                if (luma < minLuma)
                {
                    minLuma = luma;
                }

                if (luma > maxLuma)
                {
                    maxLuma = luma;
                }

                if (c.Alpha == 0)
                {
                    transparent++;
                }
            }
        }

        byte avgR = (byte)Math.Round((double)sumR / total);
        byte avgG = (byte)Math.Round((double)sumG / total);
        byte avgB = (byte)Math.Round((double)sumB / total);
        return new ImageAnalysis(bitmap.Width, bitmap.Height, total,
            $"#{avgR:X2}{avgG:X2}{avgB:X2}", sumLuma / total, minLuma, maxLuma, transparent);
    }

    private static SKBitmap Decode(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Image does not exist.", sourcePath);
        }

        using FileStream stream = File.OpenRead(sourcePath);
        return SKBitmap.Decode(stream) ?? throw new InvalidDataException("The image could not be decoded.");
    }

    private static void Write(SKBitmap bitmap, string destinationPath)
    {
        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] bytes = Capture.ImageUtil.EncodeForPath(bitmap, destinationPath);
        AtomicFile.WriteAllBytes(destinationPath, bytes, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
