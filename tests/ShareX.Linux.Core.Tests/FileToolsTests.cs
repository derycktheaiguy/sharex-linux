using System.Security.Cryptography;
using ShareX.Linux.Core.Tools;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class FileToolsTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("sharex-tools-tests-");

    [Fact]
    public void ComputeHashesMatchesFrameworkHashing()
    {
        string path = Path.Combine(_temp.FullName, "sample.bin");
        byte[] bytes = "ShareX Linux parity"u8.ToArray();
        File.WriteAllBytes(path, bytes);

        FileTools.HashResult result = FileTools.ComputeHashes(path);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.Sha256);
        Assert.Equal(Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant(), result.Sha1);
        Assert.Equal(Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant(), result.Md5);
        Assert.Equal(bytes.Length, result.SizeBytes);
    }

    [Fact]
    public void ComputeHashesRejectsMissingFile()
    {
        Assert.Throws<FileNotFoundException>(() =>
            FileTools.ComputeHashes(Path.Combine(_temp.FullName, "missing.bin")));
    }

    [Fact]
    public void ResizeProducesRequestedDimensions()
    {
        string source = WritePng("source.png", 40, 20);
        string target = Path.Combine(_temp.FullName, "resized.png");

        FileTools.ResizeImage(source, target, 10, 30);

        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(10, bitmap.Width);
        Assert.Equal(30, bitmap.Height);
    }

    [Fact]
    public void ResizeRejectsOutOfRangeDimensions()
    {
        string source = WritePng("source2.png", 4, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FileTools.ResizeImage(source, Path.Combine(_temp.FullName, "x.png"), 0, 10));
    }

    [Fact]
    public void ConvertWritesReEncodedImage()
    {
        string source = WritePng("source3.png", 8, 8);
        string target = Path.Combine(_temp.FullName, "converted.webp");

        FileTools.ConvertImage(source, target);

        Assert.True(File.Exists(target));
        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(8, bitmap.Width);
        Assert.Equal(8, bitmap.Height);
    }

    [Fact]
    public void ThumbnailPreservesAspectRatioInsideBound()
    {
        string source = WritePng("thumb.png", 200, 100);
        string target = Path.Combine(_temp.FullName, "thumb-small.png");
        FileTools.ThumbnailImage(source, target, 50);
        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(50, bitmap.Width);
        Assert.Equal(25, bitmap.Height);
    }

    [Fact]
    public void Rotate90SwapsDimensions()
    {
        string source = WritePng("rot.png", 30, 10);
        string target = Path.Combine(_temp.FullName, "rot-out.png");
        FileTools.RotateImage(source, target, 90);
        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(10, bitmap.Width);
        Assert.Equal(30, bitmap.Height);
    }

    [Fact]
    public void RotateRejectsInvalidAngle()
    {
        string source = WritePng("rot2.png", 4, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FileTools.RotateImage(source, Path.Combine(_temp.FullName, "r.png"), 45));
    }

    [Fact]
    public void FlipKeepsDimensions()
    {
        string source = WritePng("flip.png", 9, 7);
        string target = Path.Combine(_temp.FullName, "flip-out.png");
        FileTools.FlipImage(source, target, horizontal: true);
        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(9, bitmap.Width);
        Assert.Equal(7, bitmap.Height);
    }

    [Fact]
    public void CropProducesRequestedRectangle()
    {
        string source = WritePng("crop.png", 20, 20);
        string target = Path.Combine(_temp.FullName, "crop-out.png");
        FileTools.CropImage(source, target, 5, 5, 6, 8);
        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(6, bitmap.Width);
        Assert.Equal(8, bitmap.Height);
    }

    [Fact]
    public void ColorSampleReturnsExpectedHex()
    {
        string path = Path.Combine(_temp.FullName, "color.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(3, 3, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(new SKColor(0x12, 0x34, 0x56));
            }

            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        ShareX.Linux.Core.Tools.ColorTools.ColorSample sample =
            ShareX.Linux.Core.Tools.ColorTools.SampleFile(path, 1, 1);
        Assert.Equal("#123456", sample.Hex);
        Assert.Equal(0x12, sample.R);
    }

    [Fact]
    public void ColorSampleRejectsOutOfBounds()
    {
        string path = WritePng("color2.png", 2, 2);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ShareX.Linux.Core.Tools.ColorTools.SampleFile(path, 5, 5));
    }

    [Fact]
    public void CombineHorizontalSumsWidths()
    {
        string first = WritePng("combine-a.png", 20, 10);
        string second = WritePng("combine-b.png", 30, 10);
        string target = Path.Combine(_temp.FullName, "combined-h.png");

        FileTools.CombineImages([first, second], target, vertical: false);

        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(50, bitmap.Width);
        Assert.Equal(10, bitmap.Height);
    }

    [Fact]
    public void CombineVerticalSumsHeights()
    {
        string first = WritePng("combine-c.png", 10, 15);
        string second = WritePng("combine-d.png", 10, 25);
        string target = Path.Combine(_temp.FullName, "combined-v.png");

        FileTools.CombineImages([first, second], target, vertical: true);

        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(10, bitmap.Width);
        Assert.Equal(40, bitmap.Height);
    }

    [Fact]
    public void CombineRejectsFewerThanTwoImages()
    {
        string only = WritePng("combine-one.png", 5, 5);
        Assert.Throws<ArgumentException>(() =>
            FileTools.CombineImages([only], Path.Combine(_temp.FullName, "x.png"), vertical: false));
    }

    [Fact]
    public void SplitWritesGridTiles()
    {
        string source = WritePng("split.png", 20, 20);
        string target = Path.Combine(_temp.FullName, "split-out.png");

        IReadOnlyList<string> tiles = FileTools.SplitImage(source, target, 2, 2);

        Assert.Equal(4, tiles.Count);
        foreach (string tile in tiles)
        {
            Assert.True(File.Exists(tile));
            using SKBitmap bitmap = SKBitmap.Decode(tile);
            Assert.Equal(10, bitmap.Width);
            Assert.Equal(10, bitmap.Height);
        }
    }

    [Fact]
    public void SplitCoversRemainderWithEdgeTiles()
    {
        string source = WritePng("split-odd.png", 21, 21);
        string target = Path.Combine(_temp.FullName, "split-odd-out.png");

        IReadOnlyList<string> tiles = FileTools.SplitImage(source, target, 2, 2);

        Assert.Equal(4, tiles.Count);
        using SKBitmap topLeft = SKBitmap.Decode(tiles[0]);
        using SKBitmap bottomRight = SKBitmap.Decode(tiles[3]);
        Assert.Equal(11, topLeft.Width);
        Assert.Equal(11, topLeft.Height);
        Assert.Equal(10, bottomRight.Width);
        Assert.Equal(10, bottomRight.Height);
    }

    [Fact]
    public void SplitRejectsInvalidGrid()
    {
        string source = WritePng("split-bad.png", 10, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FileTools.SplitImage(source, Path.Combine(_temp.FullName, "y.png"), 0, 0));
    }

    [Fact]
    public void WatermarkDrawsPixelsAndKeepsDimensions()
    {
        string source = Path.Combine(_temp.FullName, "watermark-src.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(240, 120, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Black);
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(source, data.ToArray());
        }
        string target = Path.Combine(_temp.FullName, "watermark-out.png");

        FileTools.WatermarkImage(source, target, "ShareX", "center", 1.0f, SKColors.White);

        using SKBitmap output = SKBitmap.Decode(target);
        Assert.Equal(240, output.Width);
        Assert.Equal(120, output.Height);
        bool foundWhite = false;
        for (int y = 0; y < output.Height && !foundWhite; y++)
        {
            for (int x = 0; x < output.Width; x++)
            {
                SKColor c = output.GetPixel(x, y);
                if (c.Red > 128 && c.Green > 128 && c.Blue > 128)
                {
                    foundWhite = true;
                    break;
                }
            }
        }
        Assert.True(foundWhite, "Expected watermark text pixels in the output.");
    }

    [Fact]
    public void WatermarkRejectsInvalidInput()
    {
        string source = WritePng("watermark-bad.png", 10, 10);
        string target = Path.Combine(_temp.FullName, "watermark-bad-out.png");
        Assert.Throws<ArgumentException>(() => FileTools.WatermarkImage(source, target, ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => FileTools.WatermarkImage(source, target, "x", "center", 2f));
    }

    [Fact]
    public void BeautifyAddsPaddingAndBackground()
    {
        string source = WritePng("beautify-src.png", 40, 30);
        string target = Path.Combine(_temp.FullName, "beautify-out.png");

        FileTools.BeautifyImage(source, target, padding: 20, cornerRadius: 8);

        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(80, bitmap.Width);
        Assert.Equal(70, bitmap.Height);
        SKColor corner = bitmap.GetPixel(0, 0);
        Assert.True(corner.Red > 240 && corner.Green > 240 && corner.Blue > 240,
            "Expected background color in the padded corner.");
        SKColor center = bitmap.GetPixel(40, 35);
        Assert.InRange(center.Red, (byte)(SKColors.CornflowerBlue.Red - 3), (byte)(SKColors.CornflowerBlue.Red + 3));
        Assert.InRange(center.Green, (byte)(SKColors.CornflowerBlue.Green - 3), (byte)(SKColors.CornflowerBlue.Green + 3));
    }

    [Fact]
    public void BeautifyWithZeroPaddingKeepsSize()
    {
        string source = WritePng("beautify-zero.png", 15, 15);
        string target = Path.Combine(_temp.FullName, "beautify-zero-out.png");

        FileTools.BeautifyImage(source, target, 0, 0);

        using SKBitmap bitmap = SKBitmap.Decode(target);
        Assert.Equal(15, bitmap.Width);
        Assert.Equal(15, bitmap.Height);
    }

    [Fact]
    public void BeautifyRejectsInvalidPaddingOrRadius()
    {
        string source = WritePng("beautify-bad.png", 10, 10);
        string target = Path.Combine(_temp.FullName, "beautify-bad-out.png");
        Assert.Throws<ArgumentOutOfRangeException>(() => FileTools.BeautifyImage(source, target, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FileTools.BeautifyImage(source, target, 10, -1));
    }

    [Fact]
    public void ConvertToIconWritesMultiSizeIco()
    {
        string source = WritePng("icon-src.png", 64, 64);
        string target = Path.Combine(_temp.FullName, "out.ico");

        IReadOnlyList<int> sizes = FileTools.ConvertToIcon(source, target, [16, 32, 256]);

        Assert.Equal(new[] { 16, 32, 256 }, sizes.ToArray());
        byte[] bytes = File.ReadAllBytes(target);
        Assert.Equal(0, bytes[0]);
        Assert.Equal(0, bytes[1]);
        Assert.Equal(1, bytes[2]);
        Assert.Equal(0, bytes[3]);
        Assert.Equal(3, bytes[4]);
        Assert.Equal(0, bytes[5]);
        Assert.Equal(16, bytes[6]);
        Assert.Equal(16, bytes[7]);
        Assert.Equal(32, bytes[6 + 16]);
        Assert.Equal(32, bytes[7 + 16]);
        Assert.Equal(0, bytes[6 + 32]);
        Assert.Equal(0, bytes[7 + 32]);
    }

    [Fact]
    public void CompareIdenticalImagesReportsZeroDiff()
    {
        string first = WritePng("cmp-a.png", 10, 10);
        string second = WritePng("cmp-b.png", 10, 10);
        string diff = Path.Combine(_temp.FullName, "cmp-diff.png");

        FileTools.ImageCompareResult result = FileTools.CompareImages(first, second, diff);

        Assert.Equal(0, result.DiffPixels);
        Assert.Equal(0, result.DiffPercent);
        Assert.True(File.Exists(diff));
    }

    [Fact]
    public void CompareDifferentImagesReportsDifference()
    {
        string first = WritePng("cmp-c.png", 10, 10);
        string second = Path.Combine(_temp.FullName, "cmp-d.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(10, 10, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(second, data.ToArray());
        }

        FileTools.ImageCompareResult result = FileTools.CompareImages(first, second);

        Assert.Equal(100, result.TotalPixels);
        Assert.True(result.DiffPixels > 0);
        Assert.True(result.DiffPercent > 0);
    }

    [Fact]
    public void BuildIndexHtmlListsImages()
    {
        string folder = Path.Combine(_temp.FullName, "index-folder");
        Directory.CreateDirectory(folder);
        WritePng("index-folder/one.png", 5, 5);
        WritePng("index-folder/two.jpg", 5, 5);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "not an image");
        string output = Path.Combine(_temp.FullName, "index.html");

        int count = FileTools.BuildIndexHtml(folder, output, "My folder");

        Assert.Equal(2, count);
        string html = File.ReadAllText(output);
        Assert.Contains("one.png", html);
        Assert.Contains("two.jpg", html);
        Assert.Contains("My folder", html);
        Assert.DoesNotContain("notes.txt", html);
    }

    [Fact]
    public void ReadMetadataReportsDimensionsAndFormat()
    {
        string path = WritePng("meta.png", 12, 7);

        FileTools.ImageMetadata meta = FileTools.ReadMetadata(path);

        Assert.Equal(12, meta.Width);
        Assert.Equal(7, meta.Height);
        Assert.Contains("png", meta.Format, StringComparison.OrdinalIgnoreCase);
        Assert.True(meta.SizeBytes > 0);
    }

    [Fact]
    public void AnalyzeImageReportsAverageAndRange()
    {
        string path = WritePng("analysis.png", 4, 4); // solid CornflowerBlue

        FileTools.ImageAnalysis analysis = FileTools.AnalyzeImage(path);

        Assert.Equal(16, analysis.TotalPixels);
        Assert.Equal(0, analysis.TransparentPixels);
        Assert.Equal("#6495ED", analysis.AverageHex);
        Assert.Equal(analysis.MinLuma, analysis.MaxLuma, 4);
    }

    private string WritePng(string name, int width, int height)
    {
        string path = Path.Combine(_temp.FullName, name);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.CornflowerBlue);
        }

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
