// ShareX Linux: XDG Desktop Portal ScreenCast session. GPL-3.0-or-later.
using System.Drawing;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus;

namespace ShareX.ScreenRecordingLib;

[DBusInterface("org.freedesktop.portal.ScreenCast")]
internal interface IPortalScreenCast : IDBusObject
{
    Task<ObjectPath> CreateSessionAsync(IDictionary<string, object> options);
    Task<ObjectPath> SelectSourcesAsync(ObjectPath session, IDictionary<string, object> options);
    Task<ObjectPath> StartAsync(ObjectPath session, string parentWindow, IDictionary<string, object> options);
    Task<CloseSafeHandle> OpenPipeWireRemoteAsync(ObjectPath session, IDictionary<string, object> options);
    Task<T> GetAsync<T>(string property);
}

[DBusInterface("org.freedesktop.portal.Request")]
internal interface IPortalRequest : IDBusObject
{
    Task<IDisposable> WatchResponseAsync(Action<(uint Response, IDictionary<string, object> Results)> handler, Action<Exception>? onError = null);
    Task CloseAsync();
}

[DBusInterface("org.freedesktop.portal.Session")]
internal interface IPortalSession : IDBusObject
{
    Task CloseAsync();
    Task<IDisposable> WatchClosedAsync(Action<IDictionary<string, object>> handler, Action<Exception>? onError = null);
}

/// <summary>A shared monitor. Bounds are the X11 desktop pixels it covers.</summary>
internal sealed record PortalStream(uint Node, Rectangle Bounds);

/// <summary>An approved screen sharing session. The portal shows its own dialog the first time.</summary>
internal sealed class PortalScreenCast : IAsyncDisposable
{
    private const string Service = "org.freedesktop.portal.Desktop";
    private static readonly ObjectPath PortalPath = new("/org/freedesktop/portal/desktop");
    private static readonly SemaphoreSlim ConnectionLock = new(1, 1);
    // The portal ties a restore token to the D-Bus connection, so all recordings share one connection.
    private static Connection? sharedConnection;
    private static string localName = "";
    private static string? restoreToken;

    private readonly IPortalScreenCast portal;
    private readonly IPortalSession session;
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IDisposable? closedSubscription;

    public IReadOnlyList<PortalStream> Streams { get; private set; } = [];
    /// <summary>Completes when the user stops sharing from the desktop.</summary>
    public Task Closed => closed.Task;

    private PortalScreenCast(IPortalScreenCast portal, IPortalSession session) { this.portal = portal; this.session = session; }

    /// <summary>Opens a session that covers at least part of the region.</summary>
    public static async Task<PortalScreenCast> OpenAsync(Rectangle region, bool cursor, IReadOnlyList<Rectangle> monitors, CancellationToken cancellationToken)
    {
        string? token = Interlocked.Exchange(ref restoreToken, null);
        PortalScreenCast session = await OpenOnceAsync(cursor, token, monitors, cancellationToken).ConfigureAwait(false);
        if (token != null && !session.Covers(region))
        {
            // The remembered monitors do not contain this region. Ask again.
            await session.DisposeAsync().ConfigureAwait(false);
            restoreToken = null;
            session = await OpenOnceAsync(cursor, null, monitors, cancellationToken).ConfigureAwait(false);
        }
        if (session.Streams.Any(stream => stream.Bounds.IntersectsWith(region))) return session;
        await session.DisposeAsync().ConfigureAwait(false);
        restoreToken = null;
        throw new IOException($"The shared monitor does not contain the recording region {X11Capture.Describe(region)}. Choose the monitor that shows the region.");
    }

    public bool Covers(Rectangle region) => Streams.Sum(stream =>
    {
        Rectangle part = Rectangle.Intersect(stream.Bounds, region);
        return (long)part.Width * part.Height;
    }) >= (long)region.Width * region.Height;

    /// <summary>A PipeWire connection limited to this session's streams. Each capture process needs its own.</summary>
    public async Task<SafeFileHandle> OpenRemoteAsync()
    {
        CloseSafeHandle remote = await portal.OpenPipeWireRemoteAsync(session.ObjectPath, new Dictionary<string, object>())
            .WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        // Process inheritance accepts only SafeFileHandle, so move the descriptor into one.
        SafeFileHandle result = new(remote.DangerousGetHandle(), true);
        remote.SetHandleAsInvalid();
        return result;
    }

    private static async Task<PortalScreenCast> OpenOnceAsync(bool cursor, string? token, IReadOnlyList<Rectangle> monitors, CancellationToken cancellationToken)
    {
        PortalScreenCast? result = null;
        try
        {
            Connection connection = await ConnectAsync().ConfigureAwait(false);
            IPortalScreenCast portal = connection.CreateProxy<IPortalScreenCast>(Service, PortalPath);
            uint version = await portal.GetAsync<uint>("version").WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            uint cursorModes = version >= 2 ? await portal.GetAsync<uint>("AvailableCursorModes").ConfigureAwait(false) : 0;

            IDictionary<string, object> created = await RequestAsync(connection, options =>
            {
                options["session_handle_token"] = NewToken();
                return portal.CreateSessionAsync(options);
            }, cancellationToken).ConfigureAwait(false);
            IPortalSession session = connection.CreateProxy<IPortalSession>(Service, new ObjectPath(created["session_handle"].ToString()!));
            result = new(portal, session);
            result.closedSubscription = await session.WatchClosedAsync(_ => result.closed.TrySetResult()).ConfigureAwait(false);

            await RequestAsync(connection, options =>
            {
                options["types"] = 1u; // Monitors
                options["multiple"] = true;
                uint cursorMode = cursor ? 2u : 1u; // Embedded or hidden
                if ((cursorModes & cursorMode) != 0) options["cursor_mode"] = cursorMode;
                if (version >= 4)
                {
                    options["persist_mode"] = 1u; // While this application runs
                    if (token != null) options["restore_token"] = token;
                }
                return portal.SelectSourcesAsync(session.ObjectPath, options);
            }, cancellationToken).ConfigureAwait(false);

            IDictionary<string, object> started = await RequestAsync(connection,
                options => portal.StartAsync(session.ObjectPath, "", options), cancellationToken).ConfigureAwait(false);
            if (started.TryGetValue("restore_token", out object? next)) restoreToken = next as string;
            if (!started.TryGetValue("streams", out object? streams) || streams is not ValueTuple<uint, IDictionary<string, object>>[] { Length: > 0 } list)
                throw new IOException("The desktop portal returned no screen stream.");
            result.Streams = MapStreams(list, monitors);
            return result;
        }
        catch (Exception ex)
        {
            if (result != null) await result.DisposeAsync().ConfigureAwait(false);
            if (ex is DBusException or TimeoutException or ConnectException or DisconnectedException)
                throw new IOException("Screen recording on Wayland needs a working desktop portal with ScreenCast support. " + ex.Message, ex);
            throw;
        }
    }

    private static async Task<Connection> ConnectAsync()
    {
        await ConnectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (sharedConnection != null) return sharedConnection;
            Connection connection = new(Address.Session);
            connection.StateChanged += (_, e) =>
            {
                if (e.State == ConnectionState.Disconnected && ReferenceEquals(sharedConnection, connection)) { sharedConnection = null; restoreToken = null; }
            };
            localName = (await connection.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false)).LocalName;
            return sharedConnection = connection;
        }
        finally { ConnectionLock.Release(); }
    }

    private static string NewToken() => "sharex_" + Guid.NewGuid().ToString("N");

    private static async Task<IDictionary<string, object>> RequestAsync(Connection connection,
        Func<IDictionary<string, object>, Task<ObjectPath>> call, CancellationToken cancellationToken)
    {
        string token = NewToken();
        string sender = localName.Replace(":", "", StringComparison.Ordinal).Replace('.', '_');
        TaskCompletionSource<(uint Response, IDictionary<string, object> Results)> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Subscribe before calling, because the response can arrive before the method returns.
        IPortalRequest request = connection.CreateProxy<IPortalRequest>(Service, new ObjectPath($"/org/freedesktop/portal/desktop/request/{sender}/{token}"));
        using IDisposable subscription = await request.WatchResponseAsync(result => response.TrySetResult(result),
            error => response.TrySetException(error)).ConfigureAwait(false);
        ObjectPath path = await call(new Dictionary<string, object> { ["handle_token"] = token })
            .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        IDisposable? alternate = null;
        try
        {
            if (path != request.ObjectPath)
            {
                request = connection.CreateProxy<IPortalRequest>(Service, path);
                alternate = await request.WatchResponseAsync(result => response.TrySetResult(result)).ConfigureAwait(false);
            }
            (uint code, IDictionary<string, object> results) = await response.Task.WaitAsync(TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
            if (code == 1) throw new OperationCanceledException("Screen sharing was canceled.");
            if (code != 0) throw new IOException("The desktop portal could not start screen sharing.");
            return results;
        }
        catch (Exception ex) when (ex is TimeoutException || cancellationToken.IsCancellationRequested)
        {
            // Dismiss a dialog that is still open.
            try { await request.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception close) when (close is DBusException or TimeoutException) { }
            throw;
        }
        finally { alternate?.Dispose(); }
    }

    internal static IReadOnlyList<PortalStream> MapStreams((uint Node, IDictionary<string, object> Properties)[] streams, IReadOnlyList<Rectangle> monitors) =>
        streams.Select(stream => new PortalStream(stream.Node, MapBounds(Pair(stream.Properties, "position"), Pair(stream.Properties, "size"), monitors))).ToArray();

    /// <summary>
    /// The portal reports logical coordinates. With XWayland native scaling the X11 desktop is a whole multiple
    /// of them, so find the multiple that lands on an X11 monitor.
    /// </summary>
    private static Rectangle MapBounds((int X, int Y)? position, (int X, int Y)? size, IReadOnlyList<Rectangle> monitors)
    {
        static bool Near(int a, int b) => Math.Abs(a - b) <= 2;
        if (size is not (int width, int height))
            return monitors.Count == 1 ? monitors[0] : throw new IOException("The desktop portal did not report the size of the shared monitor.");
        for (int scale = 1; scale <= 4; scale++)
        {
            Rectangle[] matches = monitors.Where(monitor => Near(monitor.Width, width * scale) && Near(monitor.Height, height * scale) &&
                (position is not (int x, int y) || (Near(monitor.X, x * scale) && Near(monitor.Y, y * scale)))).ToArray();
            if (matches.Length > 0) return matches[0];
        }
        return new(position?.X ?? 0, position?.Y ?? 0, width, height);
    }

    private static (int X, int Y)? Pair(IDictionary<string, object> properties, string name) =>
        properties.TryGetValue(name, out object? value) && value is ValueTuple<int, int> pair ? pair : null;

    public async ValueTask DisposeAsync()
    {
        closedSubscription?.Dispose();
        if (closed.Task.IsCompleted) return;
        try { await session.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is DBusException or TimeoutException or DisconnectedException or ObjectDisposedException) { }
    }
}
