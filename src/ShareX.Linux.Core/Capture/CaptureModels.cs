namespace ShareX.Linux.Core.Capture;

public enum CaptureMode
{
    Region,
    Fullscreen,
    Window,
}

public sealed record CaptureResult(string FilePath, int Width, int Height, string Backend);

public sealed class CaptureCanceledException : Exception
{
    public CaptureCanceledException(string message) : base(message)
    {
    }
}

public interface ICaptureService
{
    Task<CaptureResult> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default);
}
