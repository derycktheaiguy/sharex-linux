// ShareX Linux: child processes used by the recorder. GPL-3.0-or-later.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShareX.ScreenRecordingLib;

/// <summary>A tool started with an argument list, never through a shell. It is killed if ShareX exits.</summary>
internal sealed class ToolProcess : IAsyncDisposable
{
    private static readonly BlockingCollection<Action> Launches = [];
    private readonly Process process;
    private readonly Task readers;
    private readonly object errorSync = new();
    private string errors = "";

    public string Name { get; }
    public Task Exited { get; }
    public int ExitCode => process.ExitCode;
    public string Errors { get { lock (errorSync) return errors.Trim(); } }

    static ToolProcess()
    {
        // The kernel's parent death signal follows the thread that forked, so pool threads must not launch tools.
        new Thread(() => { foreach (Action launch in Launches.GetConsumingEnumerable()) launch(); })
            { IsBackground = true, Name = "ShareX recording tools" }.Start();
    }

    private ToolProcess(string name, Process process, Action<string>? onOutput)
    {
        Name = name;
        this.process = process;
        Exited = process.WaitForExitAsync();
        readers = Task.WhenAll(ReadAsync(process.StandardOutput, onOutput ?? (_ => { })), ReadAsync(process.StandardError, line =>
        {
            lock (errorSync) { errors += line + "\n"; if (errors.Length > 4096) errors = errors[^4096..]; }
        }));
    }

    public static async Task<ToolProcess> StartAsync(string path, IEnumerable<string> arguments, Action<string>? onOutput = null,
        params SafeHandle[] inherited) =>
        new(Path.GetFileName(path), await LaunchAsync(path, arguments, inherited).ConfigureAwait(false), onOutput);

    private static Task<Process> LaunchAsync(string path, IEnumerable<string> arguments, SafeHandle[] inherited)
    {
        ProcessStartInfo info = new(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            KillOnParentExit = true,
            InheritedHandles = [.. inherited]
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        TaskCompletionSource<Process> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Launches.Add(() =>
        {
            try { started.SetResult(Process.Start(info)!); }
            catch (Exception ex) { started.SetException(new IOException($"Could not start {path}: {ex.Message}", ex)); }
        });
        return started.Task;
    }

    private static async Task ReadAsync(StreamReader reader, Action<string> onLine)
    {
        try { while (await reader.ReadLineAsync().ConfigureAwait(false) is string line) onLine(line); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    /// <summary>ffmpeg finishes its files when it reads q. Killing it would lose the trailer.</summary>
    public void Quit()
    {
        try { process.StandardInput.Write("q\n"); process.StandardInput.Flush(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public void Kill()
    {
        try { process.Kill(true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    public async Task DrainAsync()
    {
        try { await readers.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (!Exited.IsCompleted) Kill();
        try { await Exited.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
        catch (TimeoutException) { }
        await DrainAsync().ConfigureAwait(false);
        process.Dispose();
    }

    /// <summary>Runs a tool to completion, killing it on cancellation. Throws when it fails.</summary>
    public static async Task RunAsync(string path, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        await using ToolProcess tool = await StartAsync(path, arguments).ConfigureAwait(false);
        await tool.Exited.WaitAsync(cancellationToken).ConfigureAwait(false);
        await tool.DrainAsync().ConfigureAwait(false);
        if (tool.ExitCode != 0) throw new IOException($"{tool.Name} failed with exit code {tool.ExitCode}. {tool.Errors}");
    }

    /// <summary>Starts a tool whose binary standard output the caller reads.</summary>
    public static Task<Process> StartRawAsync(string path, IEnumerable<string> arguments) => LaunchAsync(path, arguments, []);

    /// <summary>Output of a short read-only query, or null when the tool is missing, fails or takes too long.</summary>
    public static string? Capture(string tool, IEnumerable<string> arguments, TimeSpan timeout)
    {
        if (Find(tool) is not string path) return null;
        try
        {
            return Task.Run(async () =>
            {
                System.Text.StringBuilder output = new();
                await using ToolProcess process = await StartAsync(path, arguments, line => output.AppendLine(line)).ConfigureAwait(false);
                await process.Exited.WaitAsync(timeout).ConfigureAwait(false);
                await process.DrainAsync().ConfigureAwait(false);
                return process.ExitCode == 0 ? output.ToString() : null;
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { return null; }
    }

    /// <summary>Searches PATH, then the locations a desktop launcher's shorter PATH can miss.</summary>
    public static string? Find(string tool)
    {
        IEnumerable<string> directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Append(AppContext.BaseDirectory)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/bin"))
            .Append("/usr/local/bin").Append("/usr/bin");
        foreach (string directory in directories.Where(Path.IsPathRooted))
        {
            string path = Path.Combine(directory, tool);
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if (File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & execute) != 0)) return path;
        }
        return null;
    }

    public static string Require(string tool, string purpose) => Find(tool) ??
        throw new FileNotFoundException($"{purpose} needs {tool}. Install it and make it available on PATH.");

    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    public static string CreateFifo(string path)
    {
        if (mkfifo(path, 0x180) != 0) throw new IOException($"Could not create the pipe '{path}' (errno {Marshal.GetLastPInvokeError()}).");
        return path;
    }
}
