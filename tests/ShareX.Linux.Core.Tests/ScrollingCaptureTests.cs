using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class ScrollingCaptureTests
{
    private const int Width = 24;
    private const int Height = 64;

    [Fact]
    public void StitchesThreeViewportsAgainstPreviousFullFrameAndSavesExactPixels()
    {
        var stitch = new ScrollingStitcher();
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 0));
        Assert.False(stitch.CanSave);
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 21));  // 43 overlap, 21 appended
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 33));  // 52 overlap, cannot use the last strip
        Assert.True(stitch.CanSave);

        DirectoryInfo dir = Directory.CreateTempSubdirectory("sharex-stitch-test-");
        try
        {
            var config = new AppConfig
            {
                CaptureDirectory = dir.FullName,
                FilenamePattern = "scroll-%width-%height",
                SubfolderPattern = "",
                AfterCapture = AfterCaptureAction.Upload,
            };
            CaptureResult result = stitch.SaveToLibrary(config);
            Assert.Equal(Path.Combine(dir.FullName, "scroll-24-97.png"), result.FilePath);
            Assert.Equal((Width, 97, "x11-scroll"), (result.Width, result.Height, result.Backend));
            using SKBitmap decoded = SKBitmap.Decode(result.FilePath);
            using SKBitmap expected = Frame(0, height: 97);
            Assert.Equal(expected.Pixels, decoded.Pixels);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void DuplicateDoesNotConsumeAFrameOrAddRows()
    {
        var stitch = new ScrollingStitcher();
        Add(stitch, 0);
        Assert.Equal(ViewportResult.Duplicate, Add(stitch, 0));
        Assert.Equal((1, Height, false), (stitch.Count, stitch.Height, stitch.CanSave));
        Add(stitch, 20);
        Assert.Equal(ViewportResult.Duplicate, Add(stitch, 20));
        Assert.Equal((2, 84, true), (stitch.Count, stitch.Height, stitch.CanSave));
    }

    [Fact]
    public void MismatchBlocksPublicationUntilADistinctFrameMatchesTheLastAcceptedViewport()
    {
        var stitch = new ScrollingStitcher();
        Add(stitch, 0);
        Add(stitch, 20);
        Assert.Equal(ViewportResult.Mismatch, Add(stitch, 100));
        Assert.Equal((2, 84, false), (stitch.Count, stitch.Height, stitch.CanSave));
        Assert.Throws<InvalidOperationException>(() => stitch.SaveToLibrary(new AppConfig()));
        Assert.Equal(ViewportResult.Duplicate, Add(stitch, 20));
        Assert.False(stitch.CanSave);
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 32));
        Assert.Equal((3, 96, true), (stitch.Count, stitch.Height, stitch.CanSave));
    }

    [Fact]
    public void AChangeInOneOverlappingPixelOrGeometryRejectsTheFrame()
    {
        var stitch = new ScrollingStitcher();
        Add(stitch, 0);
        using SKBitmap frame = Frame(20);
        frame.SetPixel(Width - 1, 31, SKColors.Magenta);
        Assert.Equal(ViewportResult.Mismatch, stitch.AddViewport(frame));
        using SKBitmap narrower = Frame(20, Width - 1);
        Assert.Equal(ViewportResult.Mismatch, stitch.AddViewport(narrower));
        Assert.Equal(1, stitch.Count);
    }

    [Fact]
    public void InsufficientOverlapAndBackwardScrollingAreRejected()
    {
        var stitch = new ScrollingStitcher();
        Add(stitch, 20);
        Assert.Equal(ViewportResult.Mismatch, Add(stitch, 69)); // only 15 overlapping rows
        Assert.Equal(ViewportResult.Mismatch, Add(stitch, 0));
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 68)); // exactly 16 overlapping rows
    }

    [Fact]
    public void AmbiguousPeriodicOverlapIsRejected()
    {
        using SKBitmap first = Frame(0);
        using SKBitmap next = Frame(0);
        for (int y = 0; y < Height; y++)
        {
            first.Erase(new SKColor((byte)(y % 7), 0, 0), new SKRectI(0, y, Width, y + 1));
            next.Erase(new SKColor((byte)((y + 2) % 7), 0, 0), new SKRectI(0, y, Width, y + 1));
        }
        var stitch = new ScrollingStitcher();
        Assert.Equal(ViewportResult.Accepted, stitch.AddViewport(first));
        Assert.Equal(ViewportResult.Mismatch, stitch.AddViewport(next));
    }

    [Fact]
    public void EnforcesFrameCountWithoutRetainingTheRejectedFrame()
    {
        var stitch = new ScrollingStitcher(maxViewports: 3, maxOutputPixels: 3000);
        Add(stitch, 0);
        Add(stitch, 12);
        Add(stitch, 24);
        Assert.True(stitch.IsAtLimit);
        Assert.True(stitch.CanSave);
        Assert.Equal(ViewportResult.LimitReached, Add(stitch, 36));
        Assert.Equal((3, 88, false), (stitch.Count, stitch.Height, stitch.CanSave));
    }

    [Fact]
    public void EnforcesDecodedPixelBudgetAndCanRetryWithFewerNewRows()
    {
        var stitch = new ScrollingStitcher(maxViewports: 40, maxOutputPixels: Width * 83);
        using SKBitmap tooLarge = Frame(0, height: 84);
        Assert.Equal(ViewportResult.LimitReached, stitch.AddViewport(tooLarge));
        Assert.Equal(0, stitch.Count);
        Add(stitch, 0);
        Assert.Equal(ViewportResult.LimitReached, Add(stitch, 20));
        Assert.Equal((1, Height, false), (stitch.Count, stitch.Height, stitch.CanSave));
        Assert.Equal(ViewportResult.Accepted, Add(stitch, 19));
        Assert.True(stitch.IsAtLimit);
        Assert.True(stitch.CanSave);
        Assert.False(ScrollingStitcher.IsViewportSizeSupported(int.MaxValue, int.MaxValue));
    }

    [Theory]
    [InlineData(true, ":10.1", "x11", null, null, "unix/:10.1")]
    [InlineData(true, "unix/:0", null, null, null, "unix/:0")]
    [InlineData(true, "unix:2", "x11", null, null, "unix/:2")]
    [InlineData(true, ":2", "Wayland", null, null, null)]
    [InlineData(true, ":2", "x11", "wayland-0", null, null)]
    [InlineData(true, ":2", "x11", null, "4", null)]
    [InlineData(true, "localhost:10.0", "x11", null, null, null)]
    [InlineData(true, "tcp/:0", "x11", null, null, null)]
    [InlineData(true, null, "x11", null, null, null)]
    [InlineData(false, ":0", "x11", null, null, null)]
    public void OnlyUsesLocalX11(bool linux, string? display, string? session, string? wayland, string? socket, string? expected) =>
        Assert.Equal(expected, X11CaptureBackend.LocalScrollingDisplay(linux, display, session, wayland, socket));

    [Fact]
    public void ValidatesRectangleAndAreaBeforeReadingX11Pixels()
    {
        Assert.True(X11CaptureBackend.FitsWithin(new SKRectI(2, 3, 22, 13), 100, 100, 200));
        Assert.False(X11CaptureBackend.FitsWithin(new SKRectI(2, 3, 22, 13), 100, 100, 199));
        Assert.False(X11CaptureBackend.FitsWithin(new SKRectI(-1, 0, 4, 4), 100, 100, 200));
        Assert.False(X11CaptureBackend.FitsWithin(new SKRectI(0, 97, 4, 101), 100, 100, 200));
        Assert.False(X11CaptureBackend.FitsWithin(new SKRectI(5, 5, 5, 10), 100, 100, 200));
        Assert.False(X11CaptureBackend.FitsWithin(new SKRectI(0, 0, int.MaxValue, int.MaxValue), int.MaxValue, int.MaxValue, 200));
    }

    private static ViewportResult Add(ScrollingStitcher stitch, int offset)
    {
        using SKBitmap frame = Frame(offset);
        return stitch.AddViewport(frame);
    }

    private static SKBitmap Frame(int offset, int width = Width, int height = Height)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bitmap.SetPixel(x, y, new SKColor((byte)(y + offset), (byte)x, (byte)(x ^ (y + offset))));
        }
        return bitmap;
    }
}
