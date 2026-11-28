using ShareX.Linux.Core;

namespace ShareX.Linux.Core.Tests;

public sealed class PathDisplayTests
{
    [Fact]
    public void HomePrefixBecomesTilde()
    {
        string path = Path.Combine(AppPaths.Home, "Pictures", "ShareX");
        Assert.Equal(Path.Combine("~", "Pictures", "ShareX"), PathDisplay.ShortenHome(path));
    }

    [Fact]
    public void HomeItselfBecomesTilde()
    {
        Assert.Equal("~", PathDisplay.ShortenHome(AppPaths.Home));
    }

    [Fact]
    public void OutsidePathsAreUnchanged()
    {
        Assert.Equal("/var/tmp/shot.png", PathDisplay.ShortenHome("/var/tmp/shot.png"));
        Assert.Equal("", PathDisplay.ShortenHome(""));
    }
}
