namespace ShareX.Linux.Core;

/// <summary>Shortens paths under the user's home directory for display without exposing the username.</summary>
public static class PathDisplay
{
    public static string ShortenHome(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path ?? "";
        }

        string home = AppPaths.Home.TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(path, home, StringComparison.Ordinal))
        {
            return "~";
        }

        string prefix = home + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
    }
}
