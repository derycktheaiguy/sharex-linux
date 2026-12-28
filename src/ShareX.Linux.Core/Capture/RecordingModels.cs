using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ShareX.Linux.Core.Tests")]

namespace ShareX.Linux.Core.Capture;

public enum RecordingFormat
{
    Mp4,
    Gif,
}

public enum RecordingScope
{
    Fullscreen,
    Region,
}

public sealed record RecordingTarget(RecordingScope Scope, int X, int Y, int Width, int Height, string? AudioDevice)
{
    public static RecordingTarget Fullscreen(int width, int height) =>
        new(RecordingScope.Fullscreen, 0, 0, width, height, null);

    public static RecordingTarget Region(int x, int y, int width, int height) =>
        new(RecordingScope.Region, x, y, width, height, null);

    /// <summary>Records the same scope with an ALSA audio input device (e.g. "hw:2,0").</summary>
    public RecordingTarget WithAudio(string audioDevice) =>
        this with { AudioDevice = audioDevice };

    /// <summary>Records without audio.</summary>
    public RecordingTarget WithoutAudio() =>
        this with { AudioDevice = null };
}

public sealed class RecordingException : Exception
{
    public RecordingException(string message) : base(message) { }
    public RecordingException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Encodes one continuous session. Only an explicit stop can produce a successful result.</summary>
internal interface IRecordingBackend
{
    string? UnavailableReason { get; }

    Task RecordAsync(RecordingFormat format, RecordingTarget target, Func<int, int, string> stageOutput,
        long maxOutputBytes, Task stopRequested, Action onStarted, CancellationToken cancellationToken);
}
