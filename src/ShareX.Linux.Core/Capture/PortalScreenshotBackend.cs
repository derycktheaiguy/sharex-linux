using System.Diagnostics;
using Tmds.DBus;

namespace ShareX.Linux.Core.Capture;

public sealed class CaptureUnavailableException : Exception
{
    public CaptureUnavailableException(string message) : base(message)
    {
    }

    public CaptureUnavailableException(string message, Exception inner) : base(message, inner)
    {
    }
}

[DBusInterface("org.freedesktop.portal.Screenshot")]
public interface IPortalScreenshot : IDBusObject
{
    Task<ObjectPath> ScreenshotAsync(string parentWindow, IDictionary<string, object> options);
}

[DBusInterface("org.freedesktop.portal.Request")]
public interface IPortalRequest : IDBusObject
{
    Task<IDisposable> WatchResponseAsync(
        Action<(uint Response, IDictionary<string, object> Results)> handler,
        Action<Exception>? onError = null);

    Task CloseAsync();
}

[DBusInterface("org.freedesktop.DBus")]
public interface IDBusDaemon : IDBusObject
{
    Task<bool> NameHasOwnerAsync(string name);
}

/// <summary>
/// Screenshot through the XDG Desktop Portal. On GNOME Wayland the portal displays the
/// system capture UI, which is the only sanctioned way an application can capture the screen.
/// </summary>
public sealed class PortalScreenshotBackend : ICaptureBackend
{
    private const string PortalService = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromMinutes(5);

    public string Name => "portal";

    public static async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var connection = new Connection(Address.Session);
            await connection.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var daemon = connection.CreateProxy<IDBusDaemon>("org.freedesktop.DBus", new ObjectPath("/org/freedesktop/DBus"));
            return await daemon.NameHasOwnerAsync(PortalService)
                .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusException or TimeoutException or IOException or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<string> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default)
    {
        string token = "sharex_" + Guid.NewGuid().ToString("N");
        var options = new Dictionary<string, object>
        {
            ["handle_token"] = token,
            ["interactive"] = mode is CaptureMode.Region or CaptureMode.Window,
            ["modal"] = false,
        };

        using var connection = new Connection(Address.Session);
        ConnectionInfo info = await connection.ConnectAsync()
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);

        string sender = info.LocalName.Replace(":", "", StringComparison.Ordinal).Replace('.', '_');
        var predictedPath = new ObjectPath($"/org/freedesktop/portal/desktop/request/{sender}/{token}");
        var requestProxy = connection.CreateProxy<IPortalRequest>(PortalService, predictedPath);
        var completion = new TaskCompletionSource<(uint Response, IDictionary<string, object> Results)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        using IDisposable subscription = await requestProxy
            .WatchResponseAsync(result => completion.TrySetResult(result), _ => { })
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);

        IDisposable? alternateSubscription = null;
        try
        {
            var portal = connection.CreateProxy<IPortalScreenshot>(PortalService, new ObjectPath(PortalPath));
            ObjectPath returnedPath = await portal.ScreenshotAsync("", options)
                .WaitAsync(TimeSpan.FromSeconds(15), cancellationToken)
                .ConfigureAwait(false);

            if (returnedPath != predictedPath)
            {
                // The portal is allowed to choose another handle; subscribe to it before waiting.
                var alternate = connection.CreateProxy<IPortalRequest>(PortalService, returnedPath);
                alternateSubscription = await alternate
                    .WatchResponseAsync(result => completion.TrySetResult(result), _ => { })
                    .ConfigureAwait(false);
            }

            (uint response, IDictionary<string, object> results) = await completion.Task
                .WaitAsync(CaptureTimeout, cancellationToken)
                .ConfigureAwait(false);

            if (response == 1)
            {
                throw new CaptureCanceledException("Capture was canceled.");
            }

            if (response != 0)
            {
                throw new CaptureUnavailableException("The desktop portal could not complete the capture.");
            }

            if (!results.TryGetValue("uri", out object? uriValue) || uriValue is not string uriText)
            {
                throw new CaptureUnavailableException("The desktop portal returned no file.");
            }

            if (!Uri.TryCreate(uriText, UriKind.Absolute, out Uri? uri) || uri.Scheme != "file")
            {
                throw new CaptureUnavailableException("The desktop portal returned an unsupported location.");
            }

            string path = uri.LocalPath;
            if (!File.Exists(path))
            {
                throw new CaptureUnavailableException("The desktop portal file does not exist.");
            }

            return path;
        }
        catch (TimeoutException ex)
        {
            throw new CaptureUnavailableException("The desktop portal did not answer in time.", ex);
        }
        catch (DBusException ex)
        {
            throw new CaptureUnavailableException("The desktop portal is not reachable.", ex);
        }
        finally
        {
            alternateSubscription?.Dispose();
        }
    }

    public static string LocalPathFromUri(string uriText)
    {
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out Uri? uri) || uri.Scheme != "file")
        {
            throw new ArgumentException("Only file: URIs are accepted.", nameof(uriText));
        }

        return uri.LocalPath;
    }
}
