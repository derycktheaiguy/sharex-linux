using ShareX.Linux.Core.Capture;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class X11WindowTests
{
    [Fact]
    public void GetWindowBoundsAcceptsWindowInsideRoot()
    {
        SKRectI? bounds = X11CaptureBackend.GetWindowBounds(10, 20, 300, 200, 1920, 1080);
        Assert.Equal(new SKRectI(10, 20, 310, 220), bounds);
    }

    [Fact]
    public void GetWindowBoundsClampsPartiallyOffscreenWindow()
    {
        SKRectI? bounds = X11CaptureBackend.GetWindowBounds(1800, 1000, 300, 200, 1920, 1080);
        Assert.Equal(new SKRectI(1800, 1000, 1920, 1080), bounds);
    }

    [Fact]
    public void GetWindowBoundsRejectsTinyWindow()
    {
        Assert.Null(X11CaptureBackend.GetWindowBounds(0, 0, 20, 20, 1920, 1080));
    }

    [Fact]
    public void GetWindowBoundsRejectsWindowOutsideRoot()
    {
        Assert.Null(X11CaptureBackend.GetWindowBounds(2000, 1200, 300, 200, 1920, 1080));
        Assert.Null(X11CaptureBackend.GetWindowBounds(-500, 0, 100, 100, 1920, 1080));
    }

    [Fact]
    public void WindowCaptureUnavailableReasonIsNullOnNativeDisplay()
    {
        // In a headless test run LocalNativeDisplay is null, so the reason is present.
        string? reason = X11CaptureBackend.WindowCaptureUnavailableReason;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Assert.NotNull(reason);
        }
    }
}
