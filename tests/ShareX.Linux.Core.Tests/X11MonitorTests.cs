using ShareX.Linux.Core.Capture;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class X11MonitorTests
{
    private static readonly SKRectI Left = new(0, 0, 700, 860);
    private static readonly SKRectI Right = new(700, 40, 1300, 840);

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(699, 859, false)]
    [InlineData(700, 40, true)]
    [InlineData(1299, 839, true)]
    public void PointerSelectsTheContainingMonitor(int x, int y, bool right) =>
        Assert.Equal(right ? Right : Left,
            X11CaptureBackend.ResolvePointerMonitor([Monitor("Left", Left), Monitor("Right", Right, atom: 2)], x, y));

    [Theory]
    [InlineData(700, 39)]
    [InlineData(1299, 840)]
    [InlineData(-1, 0)]
    [InlineData(1300, 40)]
    public void PointerInGapOrOutsideDoesNotFallBack(int x, int y) =>
        Assert.Throws<CaptureUnavailableException>(() =>
            X11CaptureBackend.ResolvePointerMonitor([Monitor("Left", Left), Monitor("Right", Right, atom: 2)], x, y));

    [Fact]
    public void PointerRejectsAmbiguousOverlapButAllowsIdenticalMirrors()
    {
        X11Monitor left = Monitor("Left", Left);
        Assert.Throws<CaptureUnavailableException>(() =>
            X11CaptureBackend.ResolvePointerMonitor([left, Monitor("Overlap", new(0, 0, 750, 800), atom: 2)], 20, 20));
        Assert.Equal(Left, X11CaptureBackend.ResolvePointerMonitor([left, Monitor("Mirror", Left, atom: 2)], 20, 20));
    }

    [Fact]
    public void NamedSelectionMatchesIdentityAndGeometryNotPositionInList()
    {
        X11Monitor selected = Monitor("Right", Right, atom: 2);
        Assert.Equal(Right, X11CaptureBackend.ResolveSelectedMonitor([Monitor("Right", Right, atom: 2), Monitor("Left", Left)], selected));

        foreach (X11Monitor replacement in new[]
        {
            Monitor("Right", new(699, 40, 1300, 840), atom: 2),
            Monitor("Right", new(700, 41, 1300, 841), atom: 2),
            Monitor("Right", Right, atom: 2, outputs: "8"),
            Monitor("Right", Right, atom: 3),
            Monitor("Renamed", Right, atom: 2),
            Monitor("Right", Right, atom: 2, display: "unix/:102"),
            Monitor("Right", Right, atom: 2, root: 5),
        })
        {
            Assert.Throws<CaptureUnavailableException>(() => X11CaptureBackend.ResolveSelectedMonitor([replacement], selected));
        }

        Assert.Throws<CaptureUnavailableException>(() => X11CaptureBackend.ResolveSelectedMonitor([Monitor("Left", Left)], selected));
    }

    [Theory]
    [InlineData(-1, 0, 600, 800)]
    [InlineData(0, -1, 600, 800)]
    [InlineData(700, 40, 601, 800)]
    [InlineData(700, 40, 600, 821)]
    [InlineData(700, 40, 0, 800)]
    [InlineData(700, 40, int.MaxValue, 800)]
    public void InvalidMonitorGeometryIsSkippedWithoutClippingOrOverflow(int x, int y, int width, int height) =>
        Assert.Null(X11CaptureBackend.GetMonitorBounds(x, y, width, height, 1300, 860));

    [Fact]
    public void ValidMonitorRetainsOffset() =>
        Assert.Equal(Right, X11CaptureBackend.GetMonitorBounds(700, 40, 600, 800, 1300, 860));

    [Fact]
    public void NullNamedSelectionCannotBecomeActiveMonitorCapture()
    {
        var service = new CaptureService(() => throw new InvalidOperationException("Capture must not start."));
        Assert.Throws<ArgumentNullException>("monitor", () => { _ = service.CaptureSelectedMonitorAsync(null!); });
    }

    private static X11Monitor Monitor(string name, SKRectI bounds, int atom = 1, string outputs = "7",
        string display = "unix/:101", int root = 4) => new(name, bounds, display, (IntPtr)root, (IntPtr)atom, outputs);
}
