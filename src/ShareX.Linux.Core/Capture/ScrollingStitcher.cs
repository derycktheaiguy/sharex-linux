using System.Runtime.InteropServices;
using ShareX.Linux.Core.Models;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

public enum ViewportResult { Accepted, Duplicate, Mismatch, LimitReached }

/// <summary>Accumulates exact, vertical-only overlaps. A rejected frame never contributes pixels.</summary>
public sealed class ScrollingStitcher
{
    public const int MaxViewports = 40;
    public const int MaxViewportPixels = 10_000_000;
    public const int MaxOutputPixels = 32_000_000;
    public const int MinimumWidth = 16;
    public const int MinimumHeight = 32;
    private const int MaxOutputHeight = 32_000;

    private readonly int _maxViewports;
    private readonly int _maxOutputPixels;
    private readonly List<byte[]> _strips = [];
    private byte[]? _previous;
    private int _viewportHeight;
    private bool _rejected;

    public ScrollingStitcher() : this(MaxViewports, MaxOutputPixels) { }

    internal ScrollingStitcher(int maxViewports, int maxOutputPixels)
    {
        _maxViewports = maxViewports;
        _maxOutputPixels = maxOutputPixels;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Count => _strips.Count;
    public bool CanSave => Count >= 2 && !_rejected;
    public bool IsAtLimit => Count >= _maxViewports || Height >= MaxOutputHeight ||
        (Width > 0 && (long)Width * (Height + 1) > _maxOutputPixels);

    public static bool IsViewportSizeSupported(int width, int height) =>
        width >= MinimumWidth && height >= MinimumHeight && height < MaxOutputHeight &&
        (long)width * height <= MaxViewportPixels;

    public ViewportResult AddViewport(SKBitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        if (!IsViewportSizeSupported(width, height) || (long)width * height > _maxOutputPixels)
        {
            return Reject(ViewportResult.LimitReached);
        }

        int stride = width * 4;
        if (bitmap.ColorType != SKColorType.Rgba8888 || bitmap.AlphaType != SKAlphaType.Opaque ||
            bitmap.RowBytes != stride || bitmap.GetPixelSpan().Length != stride * height ||
            (_previous is not null && (width != Width || height != _viewportHeight)))
        {
            return Reject(ViewportResult.Mismatch);
        }

        ReadOnlySpan<byte> pixels = bitmap.GetPixelSpan();
        if (_previous is null)
        {
            Width = width;
            Height = _viewportHeight = height;
            _strips.Add(pixels.ToArray());
            _previous = _strips[0];
        }
        else
        {
            if (pixels.SequenceEqual(_previous))
            {
                // Standing still after a rejection does not resolve the rejected seam.
                return ViewportResult.Duplicate;
            }

            int minimum = Math.Max(16, (height + 3) / 4);
            int overlap = FindOverlap(_previous, pixels, stride, height, minimum);
            if (overlap < minimum || FindOverlap(pixels, _previous, stride, height, minimum) != 0)
            {
                return Reject(ViewportResult.Mismatch);
            }

            int nextHeight = Height + height - overlap;
            if (IsAtLimit || nextHeight > MaxOutputHeight || (long)Width * nextHeight > _maxOutputPixels)
            {
                return Reject(ViewportResult.LimitReached);
            }

            // Do not overwrite the first viewport, which is also the first output strip.
            if (Count == 1)
            {
                _previous = new byte[pixels.Length];
            }
            _strips.Add(pixels[(overlap * stride)..].ToArray());
            pixels.CopyTo(_previous);
            Height = nextHeight;
        }

        _rejected = false;
        return ViewportResult.Accepted;
    }

    private ViewportResult Reject(ViewportResult result)
    {
        _rejected = true;
        return result;
    }

    // KMP over full pixel rows, not sampled columns or approximate scores. Linear in the
    // viewport pixels even on repetitive pages; the prefix table also detects ambiguous seams.
    private static int FindOverlap(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> next,
        int stride, int height, int minimum)
    {
        var prefixes = new int[height];
        int matched = 0;
        for (int y = 1; y < height; y++)
        {
            matched = ExtendMatch(next, Row(next, y, stride), stride, prefixes, matched);
            prefixes[y] = matched;
        }

        matched = 0;
        for (int y = 0; y < height; y++)
        {
            matched = ExtendMatch(next, Row(previous, y, stride), stride, prefixes, matched);
        }

        if (matched < minimum)
        {
            return 0;
        }

        // An alternative offset, or an overlap consisting entirely of one repeated row,
        // is not enough evidence that the viewports actually line up.
        return prefixes[matched - 1] >= minimum || prefixes[matched - 1] == matched - 1 ? -1 : matched;
    }

    private static int ExtendMatch(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> row, int stride,
        int[] prefixes, int matched)
    {
        while (!row.SequenceEqual(Row(pattern, matched, stride)))
        {
            if (matched == 0)
            {
                return 0;
            }
            matched = prefixes[matched - 1];
        }
        return matched + 1;
    }

    private static ReadOnlySpan<byte> Row(ReadOnlySpan<byte> pixels, int y, int stride) =>
        pixels.Slice(y * stride, stride);

    public CaptureResult SaveToLibrary(AppConfig config)
    {
        if (!CanSave)
        {
            throw new InvalidOperationException("A scrolling capture needs at least two matching viewports and no unresolved mismatch.");
        }

        DirectoryInfo staging = Directory.CreateTempSubdirectory("sharex-linux-scroll-");
        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            IntPtr pixels = bitmap.GetPixels();
            if (pixels == IntPtr.Zero)
            {
                throw new CaptureUnavailableException("Could not allocate the stitched image.");
            }

            int offset = 0;
            foreach (byte[] strip in _strips)
            {
                Marshal.Copy(strip, 0, IntPtr.Add(pixels, offset), strip.Length);
                offset += strip.Length;
            }

            using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100) ??
                throw new CaptureUnavailableException("Could not encode the stitched image.");
            string path = Path.Combine(staging.FullName, "scroll.png");
            using (FileStream stream = AtomicFile.OpenPrivateNew(path))
            {
                png.SaveTo(stream);
            }
            return CaptureLibrary.Import(path, config) with { Backend = "x11-scroll" };
        }
        finally
        {
            CaptureLibrary.TryDeleteStagedFile(Path.Combine(staging.FullName, "scroll.png"));
        }
    }
}
