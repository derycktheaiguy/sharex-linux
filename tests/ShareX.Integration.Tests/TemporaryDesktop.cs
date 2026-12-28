using System.Diagnostics;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ShareX.Integration.Tests;

/// <summary>
/// Points HOME, every XDG directory and PATH at a temporary folder, so nothing can reach the real desktop.
/// PATH holds only what a test adds, which means no real player, printer or file manager can be started.
/// </summary>
public abstract class TemporaryDesktop : IDisposable
{
    private readonly Dictionary<string, string?> _saved = [];

    protected TemporaryDesktop()
    {
        Root = Directory.CreateTempSubdirectory("sharex-").FullName;
        Set("HOME", Root);
        Set("XDG_CONFIG_HOME", Folder("config"));
        Set("XDG_DATA_HOME", Folder("data"));
        Set("XDG_CACHE_HOME", Folder("cache"));
        Set("XDG_RUNTIME_DIR", Folder("run"));
        Set("XDG_CONFIG_DIRS", Folder("etc"));
        Set("XDG_DATA_DIRS", Folder("share"));
        Set("DBUS_SESSION_BUS_ADDRESS", "unix:path=" + Path.Combine(Root, "no-bus"));
        Set("PATH", Folder("bin"));
        Set("APPIMAGE", null);
        Set("APPDIR", null);
    }

    protected string Root { get; }
    protected string Config => Path.Combine(Root, "config");
    protected string Data => Path.Combine(Root, "data");

    protected string Folder(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    protected void Set(string name, string? value)
    {
        _saved.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>Adds a program that records its arguments, one per line, and then runs the given script.</summary>
    protected string Fake(string name, string script = "exit 0", string? folder = null)
    {
        string path = Path.Combine(folder ?? Folder("bin"), name);
        File.WriteAllText(path, $"#!/bin/sh\nfor a do printf '%s\\n' \"$a\"; done >> '{Root}/{name}.log'\n{script}\n");
        File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        return path;
    }

    protected string[] Log(string name)
    {
        string path = Path.Combine(Root, name + ".log");
        for (int i = 0; i < 100 && !File.Exists(path); i++) Thread.Sleep(50);
        return File.Exists(path) ? File.ReadAllLines(path) : [];
    }

    /// <summary>Runs a real tool by absolute path inside the temporary environment.</summary>
    protected static (int ExitCode, string Output) RunTool(string path, params string[] arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo(path, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    public virtual void Dispose()
    {
        foreach ((string name, string? value) in _saved) Environment.SetEnvironmentVariable(name, value);
        Directory.Delete(Root, true);
    }
}
