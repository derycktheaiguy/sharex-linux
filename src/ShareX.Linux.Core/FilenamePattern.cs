using System.Globalization;
using System.Text;

namespace ShareX.Linux.Core;

/// <summary>
/// Expands the ShareX-style name pattern. Supported tokens:
/// %y (4-digit year), %mo, %d, %h, %mi, %s, %ms, %rand, %width, %height.
/// Unknown tokens are kept literally so a typo is visible instead of silently dropped.
/// </summary>
public static class FilenamePattern
{
    private const int MaxBaseLength = 180;

    public static string Expand(
        string pattern,
        DateTimeOffset timestamp,
        int width = 0,
        int height = 0,
        Func<int, string>? random = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        StringBuilder builder = new(pattern.Length + 24);
        for (int i = 0; i < pattern.Length; i++)
        {
            char current = pattern[i];
            if (current != '%')
            {
                builder.Append(current);
                continue;
            }

            string? token = MatchToken(pattern, i, out int consumed);
            if (token is null)
            {
                builder.Append('%');
                continue;
            }

            builder.Append(token switch
            {
                "y" => timestamp.Year.ToString("D4", CultureInfo.InvariantCulture),
                "mo" => timestamp.Month.ToString("D2", CultureInfo.InvariantCulture),
                "d" => timestamp.Day.ToString("D2", CultureInfo.InvariantCulture),
                "h" => timestamp.Hour.ToString("D2", CultureInfo.InvariantCulture),
                "mi" => timestamp.Minute.ToString("D2", CultureInfo.InvariantCulture),
                "s" => timestamp.Second.ToString("D2", CultureInfo.InvariantCulture),
                "ms" => timestamp.Millisecond.ToString("D3", CultureInfo.InvariantCulture),
                "rand" => (random ?? DefaultRandom)(8),
                "width" => width.ToString(CultureInfo.InvariantCulture),
                "height" => height.ToString(CultureInfo.InvariantCulture),
                _ => "%" + token,
            });
            i += consumed - 1;
        }

        return builder.ToString();
    }

    /// <summary>Builds a safe relative path from the subfolder and filename patterns.</summary>
    public static string BuildRelativePath(
        string subfolderPattern,
        string filenamePattern,
        string extension,
        DateTimeOffset timestamp,
        int width,
        int height,
        Func<int, string>? random = null)
    {
        string extensionValue = extension.Trim().TrimStart('.');
        if (extensionValue.Length == 0)
        {
            extensionValue = "png";
        }

        string fileName = SanitizeFileName(
            Expand(filenamePattern, timestamp, width, height, random),
            extensionValue);
        string folder = Expand(subfolderPattern ?? "", timestamp, width, height, random);
        string safeFolder = SanitizeFolder(folder);

        return safeFolder.Length == 0 ? fileName : Path.Combine(safeFolder, fileName);
    }

    public static string SanitizeFileName(string name, string extension)
    {
        string sanitized = Sanitize(name);
        if (sanitized.Length == 0)
        {
            sanitized = "ShareX";
        }

        if (sanitized.Length > MaxBaseLength)
        {
            sanitized = sanitized[..MaxBaseLength].TrimEnd('.', ' ');
        }

        return sanitized + "." + extension;
    }

    /// <summary>Removes path separators, control characters, and traversal segments.</summary>
    public static string SanitizeFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "";
        }

        string normalized = folder.Replace('\\', '/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<string> safe = [];
        foreach (string segment in segments)
        {
            if (segment is "." or "..")
            {
                continue;
            }

            string clean = Sanitize(segment);
            if (clean.Length > 0)
            {
                safe.Add(clean);
            }
        }

        return string.Join(Path.DirectorySeparatorChar, safe);
    }

    private static string Sanitize(string value)
    {
        StringBuilder builder = new(value.Length);
        foreach (char c in value)
        {
            if (char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                continue;
            }

            builder.Append(c);
        }

        string result = builder.ToString().Trim().Trim('.');
        return result;
    }

    private static string? MatchToken(string pattern, int index, out int consumed)
    {
        consumed = 0;
        string[] tokens = ["width", "height", "rand", "mo", "ms", "mi", "y", "d", "h", "s"];
        foreach (string token in tokens)
        {
            if (index + 1 + token.Length <= pattern.Length &&
                string.CompareOrdinal(pattern, index + 1, token, 0, token.Length) == 0)
            {
                consumed = token.Length + 1;
                return token;
            }
        }

        return null;
    }

    private static string DefaultRandom(int length)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        Span<char> buffer = stackalloc char[length];
        for (int i = 0; i < length; i++)
        {
            buffer[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        }

        return new string(buffer);
    }
}
