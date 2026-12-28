// ShareX Linux: decodes video frames with an ffmpeg process. GPL-3.0-or-later.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace ShareX.Tools;

internal readonly record struct LinuxVideoFrame(long Index, byte[] Pixels);

/// <summary>
/// Reads BGRA frames on a constant frame rate grid, so frame n is always shown at n / FrameRate seconds.
/// A few frames are buffered; ffmpeg waits on its pipe when nobody takes them.
/// </summary>
internal sealed class LinuxVideoReader : IDisposable
{
    private const int MaxWidth = 1920, MaxHeight = 1080;
    private readonly Channel<LinuxVideoFrame> _frames = Channel.CreateBounded<LinuxVideoFrame>(4);
    private readonly ConcurrentBag<byte[]> _pool = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Process _process;
    private volatile bool _completed;

    public int Width { get; }
    public int Height { get; }
    /// <summary>No more frames will arrive. Frames already buffered can still be read.</summary>
    public bool Completed => _completed;
    public string Error { get; private set; } = "";

    public LinuxVideoReader(string path, LinuxVideoInfo info, long firstFrame, int count = 0, int maxWidth = MaxWidth, int maxHeight = MaxHeight)
    {
        (Width, Height) = Fit(info.Width, info.Height, maxWidth, maxHeight);
        _process = LinuxFFmpeg.Start(LinuxFFmpeg.Require(), Arguments(path, info.FrameRate, firstFrame, count, Width, Height));
        _ = Task.Run(() => ReadAsync(firstFrame));
    }

    internal static (int Width, int Height) Fit(int width, int height, int maxWidth, int maxHeight)
    {
        double scale = Math.Min(1, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal static string[] Arguments(string path, double rate, long firstFrame, int count, int width, int height)
    {
        static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        // Seek half a frame early. Seeking to the exact time can drop the wanted frame to rounding.
        double early = firstFrame > 0 ? 0.5 / rate : 0;
        List<string> arguments = ["-v", "error"];
        if (firstFrame > 0) arguments.AddRange(["-ss", Number(firstFrame / rate - early)]);
        arguments.AddRange(["-i", LinuxFFmpeg.Input(path), "-map", "0:V:0", "-an", "-sn", "-dn", "-vf",
            $"setpts=PTS-{Number(early)}/TB,fps={Number(rate)}:start_time=0,scale={width}:{height}:flags=bilinear,setsar=1"]);
        if (count > 0) arguments.AddRange(["-frames:v", count.ToString(CultureInfo.InvariantCulture)]);
        arguments.AddRange(["-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"]);
        return arguments.ToArray();
    }

    private async Task ReadAsync(long index)
    {
        Task<string> error = _process.StandardError.ReadToEndAsync();
        try
        {
            Stream stream = _process.StandardOutput.BaseStream;
            while (true)
            {
                if (!_pool.TryTake(out byte[]? pixels)) pixels = GC.AllocateUninitializedArray<byte>(Width * Height * 4);
                if (await stream.ReadAtLeastAsync(pixels, pixels.Length, false, _stop.Token) < pixels.Length) break;
                await _frames.Writer.WriteAsync(new(index++, pixels), _stop.Token);
            }
            Error = (await error).Trim();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally
        {
            LinuxFFmpeg.Kill(_process);
            try { await _process.WaitForExitAsync(); await error; } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            _process.Dispose();
            _completed = true;
            _frames.Writer.TryComplete();
        }
    }

    public bool TryPeek(out LinuxVideoFrame frame) => _frames.Reader.TryPeek(out frame);
    public bool TryRead(out LinuxVideoFrame frame) => _frames.Reader.TryRead(out frame);
    public void Recycle(byte[] pixels) => _pool.Add(pixels);
    public void Dispose() => _stop.Cancel();

    /// <summary>Decodes the frame shown at a time, or the closest earlier one when the video stream ends before it.</summary>
    public static async Task<(byte[] Pixels, int Width, int Height)?> ReadStillAsync(string path, LinuxVideoInfo info, double seconds,
        CancellationToken token, int maxWidth = MaxWidth, int maxHeight = MaxHeight)
    {
        long frame = FrameAt(info, seconds);
        foreach ((double back, int count) in new[] { (0d, 1), (2d, 0), (15d, 0) })
        {
            long first = Math.Max(0, frame - (long)Math.Ceiling(back * info.FrameRate));
            using LinuxVideoReader reader = new(path, info, first, count, maxWidth, maxHeight);
            byte[]? last = null;
            await foreach (LinuxVideoFrame item in reader._frames.Reader.ReadAllAsync(token))
            {
                if (last != null) reader.Recycle(last);
                last = item.Pixels;
                if (item.Index >= frame) break;
            }
            if (last != null) return (last, reader.Width, reader.Height);
            if (reader.Error.Length > 0) throw new InvalidOperationException(reader.Error);
            if (first == 0) break;
        }
        return null;
    }

    public static long FrameAt(LinuxVideoInfo info, double seconds)
    {
        long last = Math.Max(0, (long)Math.Ceiling(info.Duration * info.FrameRate - 0.01) - 1);
        return Math.Clamp((long)Math.Floor(seconds * info.FrameRate + 0.001), 0, last);
    }
}
