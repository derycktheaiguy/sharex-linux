using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ShareX.Linux.Core.Ipc;

public sealed record IpcRequest(string Command, string? Mode = null, string? Path = null);

public sealed record IpcResponse(bool Ok, string Message);

/// <summary>
/// Single-instance IPC over a user-private Unix socket. Commands are short JSON lines and every
/// field is validated by the receiver; no shell is involved.
/// </summary>
public sealed class SingleInstance : IAsyncDisposable
{
    public const int MaxMessageBytes = 4096;
    private readonly Socket _listener;
    private readonly string _socketPath;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    private SingleInstance(Socket listener, string socketPath, Func<IpcRequest, Task<IpcResponse>> handler)
    {
        _listener = listener;
        _socketPath = socketPath;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(handler));
    }

    public static bool TryForward(string socketPath, IpcRequest request, out IpcResponse? response)
    {
        response = null;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(socketPath));
            using NetworkStream stream = new(socket, ownsSocket: false);
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n");
            if (payload.Length > MaxMessageBytes)
            {
                return false;
            }

            stream.Write(payload);
            stream.Flush();

            string? line = ReadLine(stream, MaxMessageBytes);
            if (line is null)
            {
                return true;
            }

            response = JsonSerializer.Deserialize<IpcResponse>(line);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public static SingleInstance Start(string socketPath, Func<IpcRequest, Task<IpcResponse>> handler)
    {
        string? directory = Path.GetDirectoryName(socketPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (File.Exists(socketPath))
        {
            File.Delete(socketPath);
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        listener.Listen(8);
        return new SingleInstance(listener, socketPath, handler);
    }

    private async Task AcceptLoopAsync(Func<IpcRequest, Task<IpcResponse>> handler)
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = HandleClientAsync(client, handler);
        }
    }

    private static async Task HandleClientAsync(Socket client, Func<IpcRequest, Task<IpcResponse>> handler)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = new(client, ownsSocket: false);
                string? line = await ReadLineAsync(stream, MaxMessageBytes).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                IpcRequest? request = JsonSerializer.Deserialize<IpcRequest>(line);
                IpcResponse response = request is null
                    ? new IpcResponse(false, "Malformed request.")
                    : await handler(request).ConfigureAwait(false);
                byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response) + "\n");
                await stream.WriteAsync(reply).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or JsonException or SocketException or OperationCanceledException)
            {
            }
        }
    }

    private static string? ReadLine(NetworkStream stream, int maxBytes)
    {
        using var buffer = new MemoryStream();
        byte[] one = new byte[1];
        while (buffer.Length < maxBytes)
        {
            int read = stream.Read(one, 0, 1);
            if (read == 0)
            {
                break;
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString(buffer.ToArray());
            }

            buffer.WriteByte(one[0]);
        }

        return null;
    }

    private static async Task<string?> ReadLineAsync(NetworkStream stream, int maxBytes)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[256];
        while (buffer.Length < maxBytes)
        {
            int read = await stream.ReadAsync(chunk).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            int newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            if (newline >= 0)
            {
                buffer.Write(chunk, 0, newline);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }

            buffer.Write(chunk, 0, read);
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        if (File.Exists(_socketPath))
        {
            try
            {
                File.Delete(_socketPath);
            }
            catch (IOException)
            {
            }
        }
    }
}
