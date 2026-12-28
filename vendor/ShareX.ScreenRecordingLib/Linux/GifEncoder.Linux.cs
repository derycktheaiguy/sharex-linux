// ShareX Linux: adaptive GIF encoding from the lossless capture, using ShareX's own quantizer. GPL-3.0-or-later.
using ShareX.HelpersLib;
using SkiaSharp;
using System.Diagnostics;
using System.Drawing;

namespace ShareX.ScreenRecordingLib;

/// <summary>The second half of the Windows GifWriter. Frames come from ffmpeg instead of a Direct3D cache.</summary>
internal static class GifEncoder
{
    public static async Task EncodeAsync(string ffmpeg, string list, string output, int width, int height, int fps, long frameCount,
        Action<int> progress, CancellationToken cancellationToken)
    {
        progress(0);
        using SKBitmap bitmap = new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        AdaptiveGifQuantizer quantizer = new();
        int previousProgress = 0;
        void ReportProgress(long percent)
        {
            int value = (int)Math.Min(percent, 100);
            if (value > previousProgress) { progress(value); previousProgress = value; }
        }
        // Analyze every frame once to build a stable palette for the whole recording.
        long count = await ReadFramesAsync(ffmpeg, list, bitmap, index =>
        {
            quantizer.AddFrame(bitmap);
            ReportProgress(Math.Min(20, (index + 1) * 20 / frameCount));
        }, cancellationToken).ConfigureAwait(false);
        if (count == 0) throw new IOException("The recording contains no video frames.");

        using AnimatedGifCreator creator = new(output, 0) { UseGlobalPalette = true };
        IndexedImage? previous = null, pending = null;
        Point offset = Point.Empty;
        int transparentIndex = -1;
        long writtenCentiseconds = 0;
        await ReadFramesAsync(ffmpeg, list, bitmap, index =>
        {
            IndexedImage image = quantizer.Quantize(bitmap);
            // Skip duplicate frames and encode only the rectangle containing the changes.
            Rectangle bounds = previous == null ? new(0, 0, image.Width, image.Height) : GetChangedBounds(previous, image);
            if (!bounds.IsEmpty)
            {
                if (pending != null) WriteFrame(creator, pending, offset, transparentIndex, index * TimeSpan.TicksPerSecond / fps, ref writtenCentiseconds);
                pending = CropFrame(image, previous, bounds, out transparentIndex);
                offset = bounds.Location;
            }
            previous = image;
            if (index + 1 < count) ReportProgress(20 + (index + 1) * 80 / count);
        }, cancellationToken).ConfigureAwait(false);
        WriteFrame(creator, pending!, offset, transparentIndex, count * TimeSpan.TicksPerSecond / fps, ref writtenCentiseconds);
        ReportProgress(100);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task<long> ReadFramesAsync(string ffmpeg, string list, SKBitmap bitmap, Action<long> onFrame, CancellationToken cancellationToken)
    {
        using Process process = await ToolProcess.StartRawAsync(ffmpeg, ["-hide_banner", "-loglevel", "error", "-nostdin", "-f", "concat", "-safe", "0",
            "-i", list, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]).ConfigureAwait(false);
        try
        {
            using CancellationTokenRegistration kill = cancellationToken.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
            Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            Stream stream = process.StandardOutput.BaseStream;
            byte[] pixels = new byte[bitmap.ByteCount];
            long count = 0;
            while (true)
            {
                int read = await stream.ReadAtLeastAsync(pixels, pixels.Length, false, CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (read < pixels.Length) break;
                CopyOpaque(pixels, bitmap);
                onFrame(count++);
            }
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("ffmpeg could not read the captured frames. " + await errors.ConfigureAwait(false));
            return count;
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    private static unsafe void CopyOpaque(byte[] pixels, SKBitmap bitmap)
    {
        // Captured windows can contain unused alpha bytes. Screen recordings are fully opaque.
        pixels.CopyTo(new Span<byte>((void*)bitmap.GetPixels(), pixels.Length));
        Span<uint> values = new((void*)bitmap.GetPixels(), pixels.Length / 4);
        for (int i = 0; i < values.Length; i++) values[i] |= 0xFF000000;
        bitmap.NotifyPixelsChanged();
    }

    private static Rectangle GetChangedBounds(IndexedImage previous, IndexedImage image)
    {
        int left = image.Width, top = image.Height, right = -1, bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            ReadOnlySpan<byte> current = image.Pixels.AsSpan(y * image.Width, image.Width);
            ReadOnlySpan<byte> before = previous.Pixels.AsSpan(y * image.Width, image.Width);
            int first = current.CommonPrefixLength(before);
            if (first == image.Width) continue;
            // Only search for a new right edge when pixels beyond the known edge differ.
            // Span comparisons skip unchanged rows and margins using vectorized operations.
            if (!current[(right + 1)..].SequenceEqual(before[(right + 1)..]))
            {
                int last = image.Width - 1;
                while (last > first && current[last] == before[last]) last--;
                right = last;
            }
            left = Math.Min(left, first);
            top = Math.Min(top, y);
            bottom = y;
        }
        return bottom < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    private static IndexedImage CropFrame(IndexedImage image, IndexedImage? previous, Rectangle bounds, out int transparentIndex)
    {
        transparentIndex = -1;
        if (previous != null)
        {
            Span<bool> usedColors = stackalloc bool[256];
            usedColors.Clear();
            int usedColorCount = 0;
            bool hasUnchangedPixels = false;
            for (int y = bounds.Top; y < bounds.Bottom && usedColorCount < image.Palette.Length; y++)
            {
                int start = y * image.Width + bounds.Left;
                for (int x = 0; x < bounds.Width; x++)
                {
                    byte color = image.Pixels[start + x];
                    if (color == previous.Pixels[start + x]) hasUnchangedPixels = true;
                    else if (!usedColors[color]) { usedColors[color] = true; usedColorCount++; }
                }
            }
            // Transparency is per frame. Borrow a palette index unused by changed pixels;
            // never remove a color or make pixels restoring old content transparent.
            if (hasUnchangedPixels && usedColorCount < image.Palette.Length)
                for (int color = 0; color < image.Palette.Length; color++)
                    if (!usedColors[color]) { transparentIndex = color; break; }
        }
        if (transparentIndex >= 0)
        {
            byte[] patch = new byte[checked(bounds.Width * bounds.Height)];
            for (int y = 0; y < bounds.Height; y++)
            {
                int source = (bounds.Y + y) * image.Width + bounds.X, destination = y * bounds.Width;
                for (int x = 0; x < bounds.Width; x++)
                    patch[destination + x] = image.Pixels[source + x] == previous!.Pixels[source + x]
                        ? (byte)transparentIndex : image.Pixels[source + x];
            }
            return new(bounds.Width, bounds.Height, patch, image.Palette);
        }
        if (bounds.Width == image.Width && bounds.Height == image.Height) return image;
        byte[] pixels = new byte[checked(bounds.Width * bounds.Height)];
        for (int y = 0; y < bounds.Height; y++)
            image.Pixels.AsSpan((bounds.Y + y) * image.Width + bounds.X, bounds.Width)
                .CopyTo(pixels.AsSpan(y * bounds.Width, bounds.Width));
        return new(bounds.Width, bounds.Height, pixels, image.Palette);
    }

    private static void WriteFrame(AnimatedGifCreator creator, IndexedImage image, Point offset, int transparentIndex,
        long until, ref long writtenCentiseconds)
    {
        // Round cumulative timestamps to avoid drift at rates such as 15 FPS, preserving dropped slots.
        const long ticksPerCentisecond = TimeSpan.TicksPerMillisecond * 10;
        long end = Math.Max(writtenCentiseconds + 1, (until + ticksPerCentisecond / 2) / ticksPerCentisecond);
        while (writtenCentiseconds < end)
        {
            int delay = (int)Math.Min(end - writtenCentiseconds, ushort.MaxValue);
            creator.AddFrame(image, delay * 10, offset.X, offset.Y, restoreBackground: false, transparentIndex: transparentIndex);
            writtenCentiseconds += delay;
        }
    }

}
