using ShareX.HelpersLib;
using System.Collections.Concurrent;

namespace ShareX.Integration.Tests;

public class SingleInstanceTests : TemporaryDesktop
{
    private const string Name = "82E6AC09-TEST";
    private static readonly string Pipe = new string('h', 64) + "-user-ShareX"; // A long host name must still fit in a socket path.

    [Fact]
    public void LaterInstancesSendTheirArgumentsToTheFirst()
    {
        using BlockingCollection<string[]> received = [];
        using SingleInstanceManager first = new(Name, Pipe, []);
        first.ArgumentsReceived += received.Add;
        Assert.True(first.IsFirstInstance);

        for (int i = 0; i < 50; i++)
        {
            using SingleInstanceManager next = new(Name, Pipe, ["-silent", $"/tmp/ü {i}.png"]);
            Assert.False(next.IsFirstInstance);
        }

        HashSet<string> files = [];
        for (int i = 0; i < 50; i++)
        {
            Assert.True(received.TryTake(out string[]? arguments, 5000), $"Only {i} of 50 arrived.");
            Assert.Equal("-silent", arguments[0]);
            files.Add(arguments[1]);
        }

        Assert.Equal(50, files.Count);
    }

    [Fact]
    public void ANewInstanceCanStartAfterTheFirstCloses()
    {
        using (SingleInstanceManager first = new(Name, Pipe, [])) Assert.True(first.IsFirstInstance);
        using SingleInstanceManager second = new(Name, Pipe, []);
        Assert.True(second.IsFirstInstance);
    }

    [Fact]
    public void LockIsHeldAcrossProcessesAndSessions()
    {
        Assert.False(MutexManager.IsRunning(Name));
        string path = DesktopIntegration.GetRuntimePath(Name) + ".lock";

        using (MutexManager mutex = new(Name, 0))
        {
            Assert.True(mutex.HasHandle);
            Assert.True(MutexManager.IsRunning(Name));
            using MutexManager other = new(Name, 100);
            Assert.False(other.HasHandle);
            Assert.NotEqual(0, RunTool("/usr/bin/setsid", "--wait", "/usr/bin/flock", "-n", path, "/usr/bin/true").ExitCode);
        }

        Assert.Equal(0, RunTool("/usr/bin/setsid", "--wait", "/usr/bin/flock", "-n", path, "/usr/bin/true").ExitCode);
        Assert.False(MutexManager.IsRunning(Name));
    }

    [Fact]
    public void RuntimeFolderIsPrivate()
    {
        string folder = Path.GetDirectoryName(DesktopIntegration.GetRuntimePath("x"))!;
        Assert.StartsWith(Root, folder);
        Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(folder));
    }
}
