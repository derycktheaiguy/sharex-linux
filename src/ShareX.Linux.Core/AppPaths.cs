namespace ShareX.Linux.Core;

/// <summary>
/// Resolves XDG paths. Every path is derived from environment or the user profile so the
/// application never writes outside the user's own directories.
/// </summary>
public static class AppPaths
{
    public const string AppDirName = "sharex-linux";

    public static string Home =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home
            ? home
            : throw new InvalidOperationException("Home directory could not be resolved.");

    public static string ConfigHome => Xdg("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
    public static string DataHome => Xdg("XDG_DATA_HOME", Path.Combine(Home, ".local", "share"));
    public static string CacheHome => Xdg("XDG_CACHE_HOME", Path.Combine(Home, ".cache"));
    public static string RuntimeDir => Xdg("XDG_RUNTIME_DIR", Path.Combine(CacheHome, AppDirName, "runtime"));

    public static string ConfigDir => Path.Combine(ConfigHome, AppDirName);
    public static string DataDir => Path.Combine(DataHome, AppDirName);
    public static string CacheDir => Path.Combine(CacheHome, AppDirName);
    public static string LogDir => Path.Combine(DataDir, "logs");

    public static string ConfigFile => Path.Combine(ConfigDir, "config.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.json");
    public static string CaptureDir => Path.Combine(PicturesDir, "ShareX");
    public static string SocketFile => Path.Combine(RuntimeDir, "sharex-linux.sock");

    public static string PicturesDir
    {
        get
        {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            return string.IsNullOrWhiteSpace(pictures) ? Path.Combine(Home, "Pictures") : pictures;
        }
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogDir);
        TryRestrict(ConfigDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string Xdg(string variable, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathRooted(value) ? value : fallback;
    }

    private static void TryRestrict(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, mode);
            }
            catch (IOException)
            {
                // Best effort: a pre-existing directory may be owned or mounted differently.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
