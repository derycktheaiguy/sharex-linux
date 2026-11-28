using System.Net.Sockets;
using System.Text;
using ShareX.Linux.Core.Ipc;

namespace ShareX.Linux.Core.Tests;

public sealed class IpcTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sharex-ipc-" + Guid.NewGuid().ToString("N"));

    public IpcTests()
    {
        Directory.CreateDirectory(_temp);
    }

    [Fact]
    public async Task MalformedMessageIsRejectedAndServerKeepsServing()
    {
        string socket = Path.Combine(_temp, "ipc.sock");
        await using var server = SingleInstance.Start(socket, _ => Task.FromResult(new IpcResponse(true, "ok")));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(socket));
        }

        SendRaw(socket, "this is not json\n");

        Assert.True(SingleInstance.TryForward(socket, new IpcRequest("show"), out IpcResponse? response));
        Assert.True(response!.Ok);
        Assert.Equal("ok", response.Message);
    }

    [Fact]
    public async Task OversizedMessageIsBoundedAndServerKeepsServing()
    {
        string socket = Path.Combine(_temp, "oversized.sock");
        await using var server = SingleInstance.Start(socket, _ => Task.FromResult(new IpcResponse(true, "ok")));

        // No newline: the receiver must stop at MaxMessageBytes rather than buffering forever.
        SendRaw(socket, new string('a', SingleInstance.MaxMessageBytes + 100));

        Assert.True(SingleInstance.TryForward(socket, new IpcRequest("show"), out IpcResponse? response));
        Assert.True(response!.Ok);
    }

    [Fact]
    public void ForwardWithoutAServerReturnsFalseAndNoResponse()
    {
        string socket = Path.Combine(_temp, "absent.sock");

        bool forwarded = SingleInstance.TryForward(socket, new IpcRequest("show"), out IpcResponse? response);

        Assert.False(forwarded);
        Assert.Null(response);
    }

    private static void SendRaw(string socketPath, string payload)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(socketPath));
            socket.ReceiveTimeout = 5000;
            using var stream = new NetworkStream(socket, ownsSocket: false);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            stream.Write(bytes);
            stream.Flush();

            // Drain until the server closes; a malformed or oversized message yields no reply.
            byte[] buffer = new byte[256];
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }
        catch (IOException)
        {
            // The receiver may close mid-write for an oversized payload; that is the expected bound.
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
