namespace ShareX.Linux.Core;

/// <summary>Converts command-line arguments and desktop-entry URIs to safe local paths.</summary>
public static class ArgumentPath
{
    public static string? ToLocalPath(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return null;
        }

        if (!Uri.TryCreate(argument, UriKind.Absolute, out Uri? uri))
        {
            return argument;
        }

        if (!uri.IsFile)
        {
            return null;
        }

        // file://host/path must not be treated as a local path belonging to this user.
        if (!string.IsNullOrEmpty(uri.Host) &&
            !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return string.IsNullOrEmpty(uri.Host)
            ? uri.LocalPath
            : Uri.UnescapeDataString(uri.AbsolutePath);
    }
}
