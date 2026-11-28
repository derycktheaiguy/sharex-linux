using ShareX.Linux.Core;

namespace ShareX.Linux.Core.Tests;

public sealed class ArgumentPathTests
{
    [Fact]
    public void PlainAbsolutePathIsReturned()
    {
        Assert.Equal("/tmp/shot.png", ArgumentPath.ToLocalPath("/tmp/shot.png"));
    }

    [Fact]
    public void FileUriIsDecoded()
    {
        Assert.Equal("/tmp/a b.png", ArgumentPath.ToLocalPath("file:///tmp/a%20b.png"));
        Assert.Equal("/tmp/host.png", ArgumentPath.ToLocalPath("file://localhost/tmp/host.png"));
    }

    [Fact]
    public void RemoteOrNonFileUriIsRejected()
    {
        Assert.Null(ArgumentPath.ToLocalPath("https://example.com/a.png"));
        Assert.Null(ArgumentPath.ToLocalPath("file://evil.example/etc/passwd"));
        Assert.Null(ArgumentPath.ToLocalPath("javascript:alert(1)"));
        Assert.Null(ArgumentPath.ToLocalPath(" "));
    }
}
