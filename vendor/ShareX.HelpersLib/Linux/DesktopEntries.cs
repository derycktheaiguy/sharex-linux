// Launchers, file associations and file manager menu entries, in place of Windows shortcuts and registry keys.
#nullable enable
#pragma warning disable CA1416 // These files are only used on Linux.

using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Security;

namespace ShareX.HelpersLib
{
    public static class DesktopEntries
    {
        private const string IconName = "sharex-linux";
        private const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        private static string Applications => Path.Combine(DesktopIntegration.DataHome, "applications");
        private static string MimeRoot => Path.Combine(DesktopIntegration.DataHome, "mime");
        private static string NautilusScripts => Path.Combine(DesktopIntegration.DataHome, "nautilus", "scripts");
        private static string UploadScript => Path.Combine(NautilusScripts, "Upload with ShareX");
        private static string DolphinMenu => Path.Combine(DesktopIntegration.DataHome, "kio", "servicemenus", "sharex-upload.desktop");

        /// <summary>Startup shortcuts become autostart entries and Send to shortcuts become Files (Nautilus) scripts.</summary>
        internal static string GetShortcutPath(Environment.SpecialFolder folder, string name) => folder switch
        {
            Environment.SpecialFolder.Startup => Path.Combine(DesktopIntegration.ConfigHome, "autostart", name + ".desktop"),
            Environment.SpecialFolder.SendTo => Path.Combine(NautilusScripts, name),
            _ => Path.Combine(Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify), name + ".desktop")
        };

        internal static void CreateShortcut(string path, string target, string arguments)
        {
            if (path.EndsWith(".desktop", StringComparison.Ordinal))
            {
                Write(path, Entry(Path.GetFileNameWithoutExtension(path), target, arguments));
            }
            else
            {
                Write(path, Script(target), true);
            }
        }

        /// <summary>Checks that a launcher runs the target and has not been switched off in the desktop's settings.</summary>
        internal static bool CheckShortcut(string path, string target)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            string[] lines = File.ReadAllLines(path);
            string exec = "Exec=" + Quote(target);
            return lines.Any(x => x == exec || x.StartsWith(exec + " ", StringComparison.Ordinal) || x == ScriptExec(target)) &&
                !lines.Contains("Hidden=true") && !lines.Contains("X-GNOME-Autostart-enabled=false");
        }

        public static bool CheckUploadMenu(string target) => CheckShortcut(UploadScript, target) && CheckShortcut(DolphinMenu, target);

        public static void SetUploadMenu(bool create, string target, string label)
        {
            if (create)
            {
                Write(UploadScript, Script(target), true);
                Write(DolphinMenu, "[Desktop Entry]\nType=Service\nMimeType=application/octet-stream;inode/directory;\nActions=upload;\n\n" +
                    $"[Desktop Action upload]\nName={Text(label)}\nIcon={IconName}\nExec={Quote(target)} %F\n", true);
            }
            else
            {
                Delete(UploadScript);
                Delete(DolphinMenu);
            }
        }

        public static bool CheckApplication(string id, string target) => CheckShortcut(Path.Combine(Applications, id + ".desktop"), target);

        /// <summary>Adds or removes an entry that file managers offer under Open With for the given MIME types.</summary>
        public static void SetApplication(bool create, string id, string target, string arguments, string label, string mimeTypes)
        {
            string path = Path.Combine(Applications, id + ".desktop");

            if (create)
            {
                Write(path, Entry(label, target, arguments + " %f") + $"NoDisplay=true\nMimeType={mimeTypes};\n");
            }
            else if (!Delete(path))
            {
                return;
            }

            Update("update-desktop-database", Applications);
        }

        public static bool CheckFileType(string id, string target) => File.Exists(MimePackage(id)) && CheckApplication(id, target);

        /// <summary>Adds or removes a file type and the entry that opens it.</summary>
        public static void SetFileType(bool create, string id, string target, string arguments, string label, string extension, string parentType)
        {
            string path = MimePackage(id);
            string mimeType = "application/x-" + id;

            if (create)
            {
                Write(path, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<mime-info xmlns=\"http://www.freedesktop.org/standards/shared-mime-info\">\n" +
                    $"  <mime-type type=\"{mimeType}\">\n" +
                    $"    <comment>{SecurityElement.Escape(label)}</comment>\n" +
                    $"    <sub-class-of type=\"{parentType}\"/>\n" +
                    $"    <glob pattern=\"*.{extension}\"/>\n" +
                    "  </mime-type>\n</mime-info>\n");
                Update("update-mime-database", MimeRoot);
            }
            else if (Delete(path))
            {
                Update("update-mime-database", MimeRoot);
            }

            SetApplication(create, id, target, arguments, label, mimeType);
        }

        private static string MimePackage(string id) => Path.Combine(MimeRoot, "packages", id + ".xml");

        private static string[] ChromeHosts => new[] { "google-chrome", "chromium" }
            .Select(x => Path.Combine(DesktopIntegration.ConfigHome, x, "NativeMessagingHosts", "com.getsharex.sharex.json")).ToArray();

        private static string[] FirefoxHosts =>
            [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mozilla", "native-messaging-hosts", "ShareX.json")];

        public static bool CheckBrowserHost(bool firefox, string sourceManifest)
        {
            string host = GetBrowserHostPath(sourceManifest);
            return File.Exists(host) && (firefox ? FirefoxHosts : ChromeHosts).All(x =>
                File.Exists(x) && (string?)JObject.Parse(File.ReadAllText(x))["path"] == host);
        }

        /// <summary>Installs the native messaging manifest. Browsers on Linux need an absolute host path in it.</summary>
        public static void SetBrowserHost(bool create, bool firefox, string sourceManifest)
        {
            string[] paths = firefox ? FirefoxHosts : ChromeHosts;

            if (!create)
            {
                foreach (string path in paths)
                {
                    Delete(path);
                }

                return;
            }

            string host = GetBrowserHostPath(sourceManifest);

            if (!File.Exists(host))
            {
                throw new FileNotFoundException("The browser extension host is not installed.", host);
            }

            JObject manifest = JObject.Parse(File.ReadAllText(sourceManifest));
            manifest["path"] = host;

            foreach (string path in paths)
            {
                Write(path, manifest.ToString());
            }
        }

        private static string GetBrowserHostPath(string sourceManifest) =>
            Path.Combine(Path.GetDirectoryName(sourceManifest)!, "ShareX_NativeMessagingHost");

        private static string Entry(string name, string target, string arguments) =>
            $"[Desktop Entry]\nType=Application\nName={Text(name)}\nExec={$"{Quote(target)} {arguments}".TrimEnd()}\nIcon={IconName}\nTerminal=false\n";

        // Files passes names relative to the current folder, but a running ShareX has a different one.
        private static string Script(string target) =>
            "#!/bin/sh\n# Created by ShareX\nfor f do\n  shift\n  case $f in /*) ;; *) f=$PWD/$f ;; esac\n  set -- \"$@\" \"$f\"\ndone\n" +
            ScriptExec(target) + "\n";

        private static string ScriptExec(string target) => $"exec '{target.Replace("'", "'\\''")}' \"$@\"";

        /// <summary>Quotes an Exec argument, then escapes it again as a desktop entry string.</summary>
        internal static string Quote(string argument)
        {
            if (argument.Any(char.IsControl))
            {
                throw new ArgumentException("A launcher path cannot contain control characters.", nameof(argument));
            }

            string quoted = argument.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$");
            return $"\"{quoted.Replace("\\", "\\\\").Replace("%", "%%")}\"";
        }

        private static string Text(string value) => value.Replace("\\", "\\\\").ReplaceLineEndings(" ");

        private static void Write(string path, string content, bool executable = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);

            if (executable)
            {
                File.SetUnixFileMode(path, Executable);
            }
        }

        private static bool Delete(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }

        private static void Update(string tool, string directory)
        {
            var result = DesktopIntegration.Run(tool, [directory]);

            if (result.ExitCode != 0)
            {
                DebugHelper.WriteLine($"{tool} failed: {result.Error.Trim()}");
            }
        }
    }
}
