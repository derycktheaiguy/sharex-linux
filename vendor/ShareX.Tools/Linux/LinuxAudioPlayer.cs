// ShareX Linux: plays a file's first audio track through PulseAudio or PipeWire. GPL-3.0-or-later.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ShareX.Tools;

/// <summary>Decodes with ffmpeg on its own thread. Elapsed is what the speakers have played, and paces the video.</summary>
internal sealed class LinuxAudioPlayer : IDisposable
{
    private const int Rate = 48000, BytesPerSecond = Rate * 4;
    private readonly Lock _clock = new();
    private readonly ManualResetEventSlim _start = new();
    private readonly string _path;
    private readonly double _position;
    private Process? _process;
    private volatile bool _stopped, _finished;
    private bool _running;
    private double _anchor;
    private long _anchorStamp;
    private volatile float _gain = 1;

    public float Gain { get => _gain; set => _gain = value; }
    public bool Finished => _finished;
    /// <summary>Why nothing can be heard, or null.</summary>
    public string? Error { get; private set; }

    public double Elapsed
    {
        get { lock (_clock) return _running ? _anchor + Stopwatch.GetElapsedTime(_anchorStamp).TotalSeconds : 0; }
    }

    public LinuxAudioPlayer(string path, double position)
    {
        _path = path;
        _position = position;
        new Thread(Run) { IsBackground = true, Name = "ShareX video audio" }.Start();
    }

    public void Start() => _start.Set();

    private void SetClock(double time)
    {
        lock (_clock)
        {
            // Latency estimates jitter. The clock must not step backwards.
            double current = _running ? _anchor + Stopwatch.GetElapsedTime(_anchorStamp).TotalSeconds : 0;
            _anchor = time < current && current - time < 0.1 ? current : Math.Max(0, time);
            _anchorStamp = Stopwatch.GetTimestamp();
            _running = true;
        }
    }

    private void Run()
    {
        nint stream = 0;
        try
        {
            using Process process = LinuxFFmpeg.Start(LinuxFFmpeg.Require(), ["-v", "error", "-ss", _position.ToString("0.######", CultureInfo.InvariantCulture),
                "-i", LinuxFFmpeg.Input(_path), "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", "aresample=async=1:first_pts=0",
                "-f", "s16le", "-ac", "2", "-ar", Rate.ToString(CultureInfo.InvariantCulture), "pipe:1"]);
            _process = process;
            _ = process.StandardError.ReadToEndAsync();
            try
            {
                SampleSpec spec = new() { Format = 3, Rate = Rate, Channels = 2 }; // PA_SAMPLE_S16LE
                BufferAttributes attributes = new()
                {
                    MaxLength = uint.MaxValue, TargetLength = BytesPerSecond / 10, PreBuffer = uint.MaxValue,
                    MinimumRequest = uint.MaxValue, FragmentSize = uint.MaxValue
                };
                stream = pa_simple_new(null, "ShareX", 1, null, "Video", ref spec, 0, ref attributes, out int error);
                if (stream == 0) throw new InvalidOperationException(Marshal.PtrToStringUTF8(pa_strerror(error)));
                Play(process, stream);
            }
            finally { LinuxFFmpeg.Kill(process); }
        }
        catch (Exception ex)
        {
            if (!_stopped)
            {
                Error = ex is DllNotFoundException ? "libpulse is not installed" : ex.Message;
                ToolsDiagnostics.ReportWarning(nameof(LinuxAudioPlayer), "Could not play the audio of a video.", ex);
            }
            // The video still plays, timed by the system clock.
            while (!_stopped && !_start.Wait(50)) { }
            SetClock(Elapsed);
        }
        finally
        {
            _process = null;
            if (stream != 0) pa_simple_free(stream);
            _finished = true;
        }
    }

    private void Play(Process process, nint stream)
    {
        byte[] buffer = new byte[BytesPerSecond / 50];
        Stream source = process.StandardOutput.BaseStream;
        long written = 0;
        while (!_stopped)
        {
            int length = source.ReadAtLeast(buffer, buffer.Length, false) & ~3;
            if (length == 0) break;
            while (!_start.Wait(50)) if (_stopped) return;
            Scale(MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, length)), _gain);
            if (pa_simple_write(stream, buffer, (nuint)length, out int error) < 0)
                throw new InvalidOperationException(Marshal.PtrToStringUTF8(pa_strerror(error)));
            written += length;
            ulong latency = pa_simple_get_latency(stream, out error);
            if (latency < 10_000_000) SetClock((double)written / BytesPerSecond - latency / 1000000d);
        }
        if (!_stopped)
        {
            while (!_start.Wait(50)) if (_stopped) return;
            if (written == 0) SetClock(0);
            else pa_simple_drain(stream, out _);
        }
    }

    internal static void Scale(Span<short> samples, float gain)
    {
        if (gain >= 1) return;
        for (int i = 0; i < samples.Length; i++) samples[i] = (short)(samples[i] * gain);
    }

    public void Dispose()
    {
        _stopped = true;
        Process? process = _process;
        if (process != null) LinuxFFmpeg.Kill(process);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes { public uint MaxLength, TargetLength, PreBuffer, MinimumRequest, FragmentSize; }

    private const string Simple = "libpulse-simple.so.0";
    [DllImport(Simple, CharSet = CharSet.Ansi)] private static extern nint pa_simple_new(string? server, string name, int direction, string? device,
        string streamName, ref SampleSpec spec, nint map, ref BufferAttributes attributes, out int error);
    [DllImport(Simple)] private static extern int pa_simple_write(nint stream, byte[] data, nuint bytes, out int error);
    [DllImport(Simple)] private static extern ulong pa_simple_get_latency(nint stream, out int error);
    [DllImport(Simple)] private static extern int pa_simple_drain(nint stream, out int error);
    [DllImport(Simple)] private static extern void pa_simple_free(nint stream);
    [DllImport("libpulse.so.0")] private static extern nint pa_strerror(int error);
}
