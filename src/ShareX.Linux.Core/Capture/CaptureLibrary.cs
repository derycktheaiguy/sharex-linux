using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Capture;

/// <summary>Imports a capture produced by a backend into the user's configured library.</summary>
public static class CaptureLibrary
{
    public static CaptureResult Import(string sourcePath, AppConfig config, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Capture file was not produced.", sourcePath);
        }

        (int width, int height) = ImageUtil.ReadDimensions(sourcePath);
        DateTimeOffset stamp = timestamp ?? DateTimeOffset.Now;
        string root = config.ResolveCaptureDirectory();
        string relative = FilenamePattern.BuildRelativePath(
            config.SubfolderPattern,
            config.FilenamePattern,
            Path.GetExtension(sourcePath).TrimStart('.') is { Length: > 0 } ext ? ext : "png",
            stamp,
            width,
            height);

        string destination = Path.Combine(root, relative);
        string? directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException("Capture destination could not be resolved.");
        }

        Directory.CreateDirectory(directory);
        destination = EnsureUnique(destination);

        if (PathsEqual(sourcePath, destination))
        {
            return new CaptureResult(destination, width, height, "library");
        }

        try
        {
            File.Move(sourcePath, destination, overwrite: false);
        }
        catch (IOException)
        {
            File.Copy(sourcePath, destination, overwrite: false);
            TryDeleteSource(sourcePath);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return new CaptureResult(destination, width, height, "library");
    }

    /// <summary>Portal screenshots live in the cache; remove only files we know are temporary.</summary>
    public static void TryDeleteTemporarySource(string sourcePath)
    {
        try
        {
            string full = Path.GetFullPath(sourcePath);
            string cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.CacheDir)) + Path.DirectorySeparatorChar;
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            bool ownedCache = full.StartsWith(cacheRoot, StringComparison.Ordinal);
            bool ownedTemp = full.StartsWith(tempRoot, StringComparison.Ordinal) && IsShareXTempPath(full);
            if (ownedCache || ownedTemp)
            {
                File.Delete(full);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsShareXTempPath(string fullPath)
    {
        string fileName = Path.GetFileName(fullPath);
        if (fileName.StartsWith("sharex-linux-", StringComparison.Ordinal) ||
            fileName.StartsWith("sharex-x11-", StringComparison.Ordinal))
        {
            return true;
        }

        string? directory = Path.GetDirectoryName(fullPath);
        return directory is not null &&
               Path.GetFileName(directory).StartsWith("sharex-linux-", StringComparison.Ordinal);
    }

    /// <summary>Removes the private per-capture temp directory created by the external-tool backend.</summary>
    public static void CleanupTemporaryContainer(string sourcePath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            string fullDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!fullDirectory.StartsWith(tempRoot, StringComparison.Ordinal) ||
                !Path.GetFileName(fullDirectory).StartsWith("sharex-linux-", StringComparison.Ordinal))
            {
                return;
            }

            if (Directory.Exists(fullDirectory))
            {
                Directory.Delete(fullDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteSource(string path) => TryDeleteTemporarySource(path);

    private static string EnsureUnique(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        string? directory = Path.GetDirectoryName(path);
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int i = 2; i < 10_000; i++)
        {
            string candidate = Path.Combine(directory ?? "", $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("Could not find a unique capture file name.");
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);
}
