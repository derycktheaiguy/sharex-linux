using System.Diagnostics;

namespace ShareX.Linux.Core.Capture;

public interface ICaptureBackend
{
    string Name { get; }
    Task<string> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fallback for sessions without a screenshot portal. Every command is started with an
/// argument list (never a shell) and writes to a private temporary file.
/// </summary>
public sealed class ExternalToolCaptureBackend : ICaptureBackend
{
    public string Name => "external";

    public async Task<string> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string privateDir = Path.Combine(Path.GetTempPath(), "sharex-linux-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(privateDir);
        }
        else
        {
            Directory.CreateDirectory(privateDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string output = Path.Combine(privateDir, "capture.png");
        try
        {
            bool captured = await TryCaptureAsync(mode, output, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!captured || !File.Exists(output) || new FileInfo(output).Length == 0)
            {
                throw new CaptureUnavailableException(
                    "No screenshot tool is available. Install gnome-screenshot, spectacle, grim or scrot, " +
                    "or run on a desktop that provides the XDG screenshot portal.");
            }

            AtomicFile.MakePrivate(output);
            return output;
        }
        catch
        {
            CaptureLibrary.TryDeleteTemporarySource(output);
            throw;
        }
    }

    private static async Task<bool> TryCaptureAsync(CaptureMode mode, string output, CancellationToken cancellationToken)
    {
        if (FindOnPath("gnome-screenshot") is { } gnome)
        {
            string[] args = mode switch
            {
                CaptureMode.Region => ["-a", "-f", output],
                CaptureMode.Window => ["-w", "-f", output],
                _ => ["-f", output],
            };
            if (await RunAsync(gnome, args, cancellationToken).ConfigureAwait(false) && File.Exists(output))
            {
                return true;
            }
        }

        if (FindOnPath("spectacle") is { } spectacle)
        {
            string[] args = mode switch
            {
                CaptureMode.Region => ["-b", "-n", "-r", "-o", output],
                CaptureMode.Window => ["-b", "-n", "-a", "-o", output],
                _ => ["-b", "-n", "-o", output],
            };
            if (await RunAsync(spectacle, args, cancellationToken).ConfigureAwait(false) && File.Exists(output))
            {
                return true;
            }
        }

        if (FindOnPath("grim") is { } grim)
        {
            if (mode == CaptureMode.Region && FindOnPath("slurp") is { } slurp)
            {
                string? geometry = await RunCaptureStdoutAsync(slurp, [], cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(geometry) &&
                    await RunAsync(grim, ["-g", geometry.Trim(), output], cancellationToken).ConfigureAwait(false) &&
                    File.Exists(output))
                {
                    return true;
                }
            }
            else if (mode != CaptureMode.Region)
            {
                List<string> args = ["-t", "png", output];
                if (await RunAsync(grim, args, cancellationToken).ConfigureAwait(false) && File.Exists(output))
                {
                    return true;
                }
            }
        }

        if (FindOnPath("scrot") is { } scrot)
        {
            string[] args = mode switch
            {
                CaptureMode.Region => ["-s", output],
                CaptureMode.Window => ["-u", output],
                _ => [output],
            };
            if (await RunAsync(scrot, args, cancellationToken).ConfigureAwait(false) && File.Exists(output))
            {
                return true;
            }
        }

        if (mode == CaptureMode.Fullscreen && FindOnPath("import") is { } import &&
            await RunAsync(import, ["-window", "root", output], cancellationToken).ConfigureAwait(false) &&
            File.Exists(output))
        {
            return true;
        }

        return false;
    }

    public static string? FindOnPath(string executable)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(directory, executable);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    private static async Task<bool> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = file,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                },
            };
            foreach (string argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            process.Start();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }

            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static async Task<string?> RunCaptureStdoutAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = file,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            foreach (string argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            process.Start();
            string output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }
}
