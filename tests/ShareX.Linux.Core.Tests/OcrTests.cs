using ShareX.OCR;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class OcrTests
{
    [Fact]
    public void RecognizesRenderedText()
    {
        string models = Path.Combine(AppContext.BaseDirectory, "Models");
        Assert.True(File.Exists(Path.Combine(models, "PP-OCRv6_small_det", "inference.onnx")),
            "Detection model was not copied next to the test assembly.");
        Assert.True(File.Exists(Path.Combine(models, "PP-OCRv6_small_rec", "inference.onnx")),
            "Recognition model was not copied next to the test assembly.");

        string fontPath = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        Assert.True(File.Exists(fontPath), "A test font is required.");
        using SKTypeface? typeface = SKTypeface.FromFile(fontPath);
        Assert.NotNull(typeface);

        using var bitmap = new SKBitmap(1100, 260);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var font = new SKFont(typeface, 84);
            canvas.DrawText("ShareX OCR 12345", 40, 160, SKTextAlign.Left, font, paint);
        }

        using var engine = new PaddleOCREngine(models);
        string text = engine.Recognize(bitmap).GetText(singleLine: true);

        Assert.Contains("ShareX", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("12345", text, StringComparison.Ordinal);
    }
}

public sealed class OcrLimitTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(4000, 4000, true)]
    [InlineData(20_000, 2_000, true)]
    [InlineData(0, 100, false)]
    [InlineData(-1, 100, false)]
    [InlineData(20_001, 1, false)]
    [InlineData(20_000, 20_000, false)]
    public void PixelBudgetIsEnforced(long width, long height, bool expected)
    {
        Assert.Equal(expected, ShareX.Linux.Core.OcrLimits.IsWithinPixelBudget(width, height));
    }
}
