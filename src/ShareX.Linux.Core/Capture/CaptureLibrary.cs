using System.ComponentModel;
using System.Runtime.InteropServices;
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
        string root = Path.GetFullPath(config.ResolveCaptureDirectory());
        string relative = FilenamePattern.BuildRelativePath(
            config.SubfolderPattern,
            config.FilenamePattern,
            Path.GetExtension(sourcePath).TrimStart('.') is { Length: > 0 } ext ? ext : "png",
            stamp,
            width,
            height);

        string destination = Path.Combine(root, relative);
        string directory = Path.GetDirectoryName(destination)!;
        CreateDestinationDirectory(root, directory);
        string stage = Path.Combine(directory, $".sharex-import-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (FileStream source = File.OpenRead(sourcePath))
            using (FileStream pending = AtomicFile.OpenPrivateNew(stage))
            {
                created = true;
                source.CopyTo(pending);
                pending.Flush(flushToDisk: true);
            }

            destination = Publish(stage, destination);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(stage); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        TryDeleteTemporarySource(sourcePath);
        return new CaptureResult(destination, width, height, "library");
    }

    internal static void CreateDestinationDirectory(string root, string directory)
    {
        string relative = Path.GetRelativePath(root, directory);
        string[] components = relative.Split(Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || components[0] == "..")
            throw new IOException("Capture destination is outside the configured library.");

        // The configured root can be a link; check each descendant before touching the next one.
        Directory.CreateDirectory(root);
        if (relative == ".") return;

        string current = root;
        foreach (string component in components)
        {
            current = Path.Combine(current, component);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }

            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException($"Capture destination component is not an unlinked directory: '{current}'.");
        }
    }

    /// <summary>Clean a returned backend path only if it is in the cache or a private screenshot stage.</summary>
    public static void TryDeleteTemporarySource(string sourcePath)
    {
        try
        {
            string full = Path.GetFullPath(sourcePath);
            string cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.CacheDir));
            if (IsPrivateScreenshotStage(full))
            {
                TryDeleteStagedFile(full);
            }
            else if (full.StartsWith(cacheRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                     HasUnlinkedParents(Path.GetDirectoryName(full)!, cacheRoot))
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

    private static bool HasUnlinkedParents(string directory, string root)
    {
        // The configured cache root may itself be redirected, but do not traverse links below it.
        while (!string.Equals(directory, root, StringComparison.Ordinal))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
            directory = Path.GetDirectoryName(directory)!;
        }

        return true;
    }

    private static bool IsPrivateScreenshotStage(string path)
    {
        if (Path.GetFileName(path) != "capture.png") return false;
        string directory = Path.GetDirectoryName(path)!;
        string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!string.Equals(Path.GetDirectoryName(directory), tempRoot, StringComparison.Ordinal)) return false;

        string name = Path.GetFileName(directory);
        string prefix = name.StartsWith("sharex-x11-", StringComparison.Ordinal) ? "sharex-x11-" : "sharex-linux-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _);
    }

    // Call with a known staging filename, never a discovered directory. Leave any other contents untouched.
    internal static void TryDeleteStagedFile(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        try
        {
            if ((File.GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return;

            const UnixFileMode NonOwnerAccess = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(directory) & NonOwnerAccess) != 0) return;

            File.Delete(path);
            Directory.Delete(directory, recursive: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Publish(string stage, string destination)
    {
        string directory = Path.GetDirectoryName(destination)!;
        string name = Path.GetFileNameWithoutExtension(destination);
        string extension = Path.GetExtension(destination);
        for (int i = 1; i < 10_000; i++)
        {
            string candidate = i == 1 ? destination : Path.Combine(directory, $"{name} ({i}){extension}");
            if (OperatingSystem.IsLinux())
            {
                // File.Move can fall back to copying. Require an atomic, no-replace rename on Linux.
                if (RenameAt2(AtCurrentDirectory, stage, AtCurrentDirectory, candidate, RenameNoReplace) == 0)
                    return candidate;

                int error = Marshal.GetLastPInvokeError();
                if (error == AlreadyExists) continue;
                throw new IOException($"Could not publish capture to '{candidate}'.", new Win32Exception(error));
            }

            try
            {
                File.Move(stage, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (Path.Exists(candidate)) { }
        }

        throw new IOException("Could not find a unique capture file name.");
    }

    private const int AtCurrentDirectory = -100; // AT_FDCWD
    private const uint RenameNoReplace = 1; // RENAME_NOREPLACE
    private const int AlreadyExists = 17; // EEXIST

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAt2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);
}
