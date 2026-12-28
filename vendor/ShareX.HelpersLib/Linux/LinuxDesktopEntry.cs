// ShareX Linux: per-user application entry. GPL-3.0-or-later.
#nullable enable
using System;
using System.IO;

namespace ShareX.HelpersLib;

/// <summary>Desktop portals only trust an application ID that has a matching .desktop file.</summary>
public static class LinuxDesktopEntry
{
    private const string Marker = "X-ShareX-Linux-Managed=true";

    public static void EnsureInstalled()
    {
        try
        {
            string? program = Environment.GetEnvironmentVariable("APPIMAGE");
            if (string.IsNullOrEmpty(program)) return; // Development builds and distribution packages manage their own entry.
            string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string path = Path.Combine(data, "applications", LinuxPortal.AppId + ".desktop");
            string contents = Create(program);
            if (File.Exists(path))
            {
                string current = File.ReadAllText(path);
                if (current == contents || !current.Contains(Marker)) return; // Never replace an entry the user wrote.
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string? source = Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } root ? Path.Combine(root, "sharex-linux.png") : null;
            if (File.Exists(source))
            {
                string icon = Path.Combine(data, "icons", "hicolor", "256x256", "apps", "sharex-linux.png");
                Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
                File.Copy(source, icon, true);
            }
            File.WriteAllText(path, contents);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DebugHelper.WriteException(e); }
    }

    public static string Create(string program)
    {
        // Desktop entry quoting, then string escaping of the backslashes it introduced; % would start a field code.
        string quoted = program.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("\\", "\\\\").Replace("%", "%%");
        return $"[Desktop Entry]\nType=Application\nName=ShareX Linux\nComment=Screen capture, file sharing and productivity tool\nExec=\"{quoted}\" %F\n" +
            $"Icon=sharex-linux\nTerminal=false\nCategories=Utility;Graphics;\nStartupWMClass=ShareX\n{Marker}\n";
    }
}
