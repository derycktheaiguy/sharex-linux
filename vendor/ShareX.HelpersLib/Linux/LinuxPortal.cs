// ShareX Linux: XDG Desktop Portal client. GPL-3.0-or-later.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Tmds.DBus;

namespace ShareX.HelpersLib;

[DBusInterface("org.freedesktop.portal.Screenshot")]
public interface IScreenshotPortal : IDBusObject
{
    Task<ObjectPath> ScreenshotAsync(string parentWindow, IDictionary<string, object> options);
}

[DBusInterface("org.freedesktop.portal.Request")]
public interface IRequestPortal : IDBusObject
{
    Task<IDisposable> WatchResponseAsync(Action<(uint Response, IDictionary<string, object> Results)> handler, Action<Exception>? onError = null);
}

[DBusInterface("org.freedesktop.portal.Session")]
public interface ISessionPortal : IDBusObject
{
    Task CloseAsync();
}

[DBusInterface("org.freedesktop.portal.GlobalShortcuts")]
public interface IGlobalShortcutsPortal : IDBusObject
{
    Task<ObjectPath> CreateSessionAsync(IDictionary<string, object> options);
    Task<ObjectPath> BindShortcutsAsync(ObjectPath session, (string Id, IDictionary<string, object> Options)[] shortcuts, string parentWindow, IDictionary<string, object> options);
    Task<IDisposable> WatchActivatedAsync(Action<(ObjectPath Session, string Id, ulong Timestamp, IDictionary<string, object> Options)> handler, Action<Exception>? onError = null);
}

[DBusInterface("org.freedesktop.host.portal.Registry")]
public interface IHostRegistryPortal : IDBusObject
{
    Task RegisterAsync(string appId, IDictionary<string, object> options);
}

public static class LinuxPortal
{
    public const string AppId = "io.github.sharex_linux.ShareXLinux";
    private const string Service = "org.freedesktop.portal.Desktop";
    private static readonly ObjectPath Desktop = new("/org/freedesktop/portal/desktop");
    private static readonly Lazy<Task<(Connection Connection, string Name)>> Shared = new(ConnectAsync);

    private static async Task<(Connection, string)> ConnectAsync()
    {
        LinuxDesktopEntry.EnsureInstalled();
        Connection connection = new(Address.Session);
        ConnectionInfo info = await connection.ConnectAsync().ConfigureAwait(false);
        try
        {
            // Unsandboxed apps identify themselves so the portal can remember the user's permission.
            await connection.CreateProxy<IHostRegistryPortal>(Service, Desktop).RegisterAsync(AppId, new Dictionary<string, object>()).ConfigureAwait(false);
        }
        catch (DBusException) { } // Older portal, or the .desktop file is not installed.
        return (connection, info.LocalName);
    }

    public static async Task<T> GetAsync<T>() where T : IDBusObject => (await Shared.Value.ConfigureAwait(false)).Connection.CreateProxy<T>(Service, Desktop);

    public static async Task<ISessionPortal> GetSessionAsync(ObjectPath path) =>
        (await Shared.Value.ConfigureAwait(false)).Connection.CreateProxy<ISessionPortal>(Service, path);

    /// <summary>Runs a portal request and returns its results, or null when the user declined.</summary>
    public static async Task<IDictionary<string, object>?> RequestAsync(Func<string, Task<ObjectPath>> start, TimeSpan timeout)
    {
        (Connection connection, string name) = await Shared.Value.ConfigureAwait(false);
        string token = "sharex_" + Guid.NewGuid().ToString("N");
        ObjectPath path = new($"/org/freedesktop/portal/desktop/request/{name.TrimStart(':').Replace('.', '_')}/{token}");
        TaskCompletionSource<IDictionary<string, object>?> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Subscribe before the call: a remembered permission can answer immediately.
        using IDisposable watch = await connection.CreateProxy<IRequestPortal>(Service, path).WatchResponseAsync(
            r => done.TrySetResult(r.Response == 0 ? r.Results : null), e => done.TrySetException(e)).ConfigureAwait(false);
        await start(token).ConfigureAwait(false);
        return await done.Task.WaitAsync(timeout).ConfigureAwait(false);
    }

    /// <summary>Returns PNG bytes, or null when declined. Interactive shows the desktop's own window and area picker.</summary>
    public static async Task<byte[]?> ScreenshotAsync(bool interactive)
    {
        IScreenshotPortal portal = await GetAsync<IScreenshotPortal>().ConfigureAwait(false);
        IDictionary<string, object>? results = await RequestAsync(token => portal.ScreenshotAsync("", new Dictionary<string, object>
        {
            ["handle_token"] = token, ["interactive"] = interactive, ["modal"] = false
        }), TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        if (results == null || !results.TryGetValue("uri", out object? uri) || !Uri.TryCreate(uri as string, UriKind.Absolute, out Uri? file) || !file.IsFile)
            return null;
        byte[] data = await File.ReadAllBytesAsync(file.LocalPath).ConfigureAwait(false);
        // The portal leaves a copy the user did not ask for. Remove only that exact file.
        try { File.Delete(file.LocalPath); } catch (Exception e) { DebugHelper.WriteException(e); }
        return data;
    }
}
