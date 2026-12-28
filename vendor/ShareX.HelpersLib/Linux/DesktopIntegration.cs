// Linux desktop services used by the ShareX helpers in place of the Windows shell.
#nullable enable
#pragma warning disable CA1416 // These files are only used on Linux.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: InternalsVisibleTo("ShareX.Integration.Tests")]

namespace ShareX.HelpersLib
{
    public static class DesktopIntegration
    {
        private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

        public static string ConfigHome => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        public static string DataHome => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        /// <summary>The path other programs should launch. An AppImage runs from a mount point that changes on every start.</summary>
        public static string ExecutablePath
        {
            get
            {
                string processPath = Environment.ProcessPath ?? "";
                string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
                string? appDir = Environment.GetEnvironmentVariable("APPDIR");

                // Both variables leak into programs started from another AppImage, so check that this process belongs to it.
                bool isAppImage = !string.IsNullOrEmpty(appImage) && !string.IsNullOrEmpty(appDir) && File.Exists(appImage) &&
                    processPath.StartsWith(appDir.TrimEnd('/') + "/", StringComparison.Ordinal);
                return isAppImage ? appImage! : processPath;
            }
        }

        /// <summary>Returns a path for a lock file or socket that only this user can reach.</summary>
        internal static string GetRuntimePath(string name)
        {
            string? root = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");

            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                string? cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
                root = string.IsNullOrEmpty(cache) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache") : cache;
            }

            string directory = Path.Combine(root, "ShareX");
            Directory.CreateDirectory(directory, PrivateDirectory);

            // Socket paths are limited to 107 bytes, and the pipe name contains the host and user names.
            return Path.Combine(directory, Helpers.BytesToHex(Helpers.ComputeSHA256(name)).Substring(0, 16));
        }

        public static string? FindExecutable(string name)
        {
            foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
            {
                if (Path.IsPathRooted(directory))
                {
                    string path = Path.Combine(directory, name);

                    if (File.Exists(path) && (File.GetUnixFileMode(path) & AnyExecute) != 0)
                    {
                        return path;
                    }
                }
            }

            return null;
        }

        /// <summary>Starts a program without waiting for it.</summary>
        internal static void Start(string name, params string[] arguments)
        {
            string path = FindExecutable(name) ?? throw new FileNotFoundException($"{name} is not installed.");
            using Process? process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false });
        }

        /// <summary>Runs a program to completion. The exit code is -1 if it is missing or timed out.</summary>
        internal static (int ExitCode, string Output, string Error) Run(string name, string[] arguments, byte[]? input = null, int timeout = 10000)
        {
            string? path = FindExecutable(name);

            if (path == null)
            {
                return (-1, "", $"{name} is not installed.");
            }

            ProcessStartInfo info = new(path, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.Environment["LC_ALL"] = "C";

            using Process process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();

            try
            {
                if (input != null)
                {
                    process.StandardInput.BaseStream.Write(input);
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The program exited without reading its input. Its exit code and error output say why.
            }

            if (!process.WaitForExit(timeout))
            {
                process.Kill(true);
                return (-1, "", $"{name} timed out.");
            }

            return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }

        /// <summary>Opens a file or folder in its default application.</summary>
        internal static void Open(string path) => Start("xdg-open", Path.GetFullPath(path));

        /// <summary>Shows a file selected in the file manager, or opens its folder if the file manager cannot do that.</summary>
        internal static void RevealFile(string filePath)
        {
            filePath = Path.GetFullPath(filePath);

            // Escaping also removes the quotes that would end the GVariant string.
            string uri = "file://" + string.Join('/', filePath.Split('/').Select(Uri.EscapeDataString));
            var result = Run("gdbus", ["call", "--session", "--timeout", "5", "--dest", "org.freedesktop.FileManager1",
                "--object-path", "/org/freedesktop/FileManager1", "--method", "org.freedesktop.FileManager1.ShowItems", $"['{uri}']", "''"]);

            if (result.ExitCode != 0)
            {
                DebugHelper.WriteLine("File manager could not select the file: " + result.Error.Trim());
                Open(Path.GetDirectoryName(filePath)!);
            }
        }

        internal static void PlaySound(Stream stream)
        {
            string filePath = Path.Combine(Path.GetTempPath(), $"ShareX-{Guid.NewGuid():N}.wav");

            try
            {
                using (FileStream file = new(filePath, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.CopyTo(file);
                }

                PlaySound(filePath);
            }
            finally
            {
                File.Delete(filePath);
            }
        }

        internal static void PlaySound(string filePath)
        {
            string error = "";

            foreach (string player in new[] { "pw-play", "paplay", "aplay" })
            {
                var result = Run(player, [Path.GetFullPath(filePath)], timeout: Timeout.Infinite);

                if (result.ExitCode == 0)
                {
                    return;
                }

                error += " " + result.Error.Trim();
            }

            DebugHelper.WriteLine("Unable to play sound:" + error);
        }

        /// <summary>Moves a file to the trash folder in the user's home, following the freedesktop.org trash specification.</summary>
        internal static void MoveToTrash(string filePath)
        {
            filePath = Path.GetFullPath(filePath);
            string trash = Path.Combine(DataHome, "Trash");
            string files = Path.Combine(trash, "files");
            string info = Path.Combine(trash, "info");
            Directory.CreateDirectory(files, PrivateDirectory);
            Directory.CreateDirectory(info, PrivateDirectory);

            for (int number = 1; ; number++)
            {
                string name = number == 1 ? Path.GetFileName(filePath) :
                    $"{Path.GetFileNameWithoutExtension(filePath)}.{number}{Path.GetExtension(filePath)}";
                string target = Path.Combine(files, name);
                string infoPath = Path.Combine(info, name + ".trashinfo");

                if (Path.Exists(target) || Path.Exists(infoPath))
                {
                    continue;
                }

                // CreateNew reserves the name, so another program cannot take it before the move.
                using (StreamWriter writer = new(new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write)))
                {
                    string escaped = string.Join('/', filePath.Split('/').Select(Uri.EscapeDataString));
                    writer.Write($"[Trash Info]\nPath={escaped}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
                }

                try
                {
                    File.Move(filePath, target);
                    return;
                }
                catch
                {
                    File.Delete(infoPath);
                    throw;
                }
            }
        }

        internal static string? GetOperatingSystemName()
        {
            string? path = new[] { "/etc/os-release", "/usr/lib/os-release" }.FirstOrDefault(File.Exists);
            return path == null ? null : ReadSetting(path, "PRETTY_NAME");
        }

        /// <summary>
        /// Reads a value from ShareX/system.conf, which has Name=Value lines. Files in XDG_CONFIG_DIRS are set by the
        /// administrator and win over the one in the user's configuration directory.
        /// </summary>
        public static string? GetSystemOption(string name)
        {
            return SplitDirectories("XDG_CONFIG_DIRS", "/etc/xdg").Append(ConfigHome)
                .Select(directory => ReadSetting(Path.Combine(directory, "ShareX", "system.conf"), name))
                .FirstOrDefault(value => value != null);
        }

        /// <summary>Looks up a file extension in the shared MIME database.</summary>
        internal static string? GetMimeType(string extension)
        {
            string glob = "*." + extension.TrimStart('.');
            string? best = null;
            int bestWeight = -1;

            foreach (string directory in SplitDirectories("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Prepend(DataHome))
            {
                foreach (string line in ReadLines(Path.Combine(directory, "mime", "globs2")))
                {
                    // weight:type:glob[:flags]
                    string[] fields = line.Split(':');

                    if (fields.Length >= 3 && fields[2].Equals(glob, StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(fields[0], out int weight) && weight > bestWeight)
                    {
                        best = fields[1];
                        bestWeight = weight;
                    }
                }
            }

            return best;
        }

        internal static string GetWallpaperPath()
        {
            bool dark = Run("gsettings", ["get", "org.gnome.desktop.interface", "color-scheme"]).Output.Contains("prefer-dark", StringComparison.Ordinal);
            string value = Run("gsettings", ["get", "org.gnome.desktop.background", dark ? "picture-uri-dark" : "picture-uri"]).Output.Trim().Trim('\'');
            return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.IsFile ? uri.LocalPath : "";
        }

        private static IEnumerable<string> SplitDirectories(string variable, string defaultValue)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            return (string.IsNullOrEmpty(value) ? defaultValue : value).Split(':').Where(Path.IsPathRooted);
        }

        private static string? ReadSetting(string path, string name)
        {
            string? line = ReadLines(path).FirstOrDefault(x => x.StartsWith(name + "=", StringComparison.Ordinal));
            return line?.Substring(name.Length + 1).Trim().Trim('"', '\'');
        }

        private static string[] ReadLines(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllLines(path) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugHelper.WriteException(e);
                return [];
            }
        }
    }
}
