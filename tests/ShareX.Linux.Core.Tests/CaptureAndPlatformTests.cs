using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Ipc;
using ShareX.Linux.Core.Models;
using SkiaSharp;

namespace ShareX.Linux.Core.Tests;

public sealed class CaptureAndPlatformTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sharex-capture-" + Guid.NewGuid().ToString("N"));

    public CaptureAndPlatformTests()
    {
        Directory.CreateDirectory(_temp);
    }

    [Fact]
    public void ImportsCaptureWithPatternAndDimensions()
    {
        string source = CreatePng(Path.Combine(_temp, "source.png"), 4, 3);
        AppConfig config = new()
        {
            CaptureDirectory = Path.Combine(_temp, "library"),
            FilenamePattern = "shot_%s",
            SubfolderPattern = "%y",
        };

        CaptureResult result = CaptureLibrary.Import(source, config, new DateTimeOffset(2026, 11, 28, 1, 2, 3, TimeSpan.Zero));

        Assert.Equal(4, result.Width);
        Assert.Equal(3, result.Height);
        Assert.Equal(Path.Combine(_temp, "library", "2026", "shot_03.png"), result.FilePath);
        Assert.True(File.Exists(result.FilePath));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void ImportNeverOverwritesAnExistingCapture()
    {
        string first = CreatePng(Path.Combine(_temp, "a.png"), 2, 2);
        AppConfig config = new()
        {
            CaptureDirectory = Path.Combine(_temp, "library"),
            FilenamePattern = "same",
            SubfolderPattern = "",
        };
        var stamp = new DateTimeOffset(2026, 11, 28, 1, 2, 3, TimeSpan.Zero);
        CaptureResult result1 = CaptureLibrary.Import(first, config, stamp);
        string second = CreatePng(Path.Combine(_temp, "b.png"), 2, 2);
        CaptureResult result2 = CaptureLibrary.Import(second, config, stamp);

        Assert.NotEqual(result1.FilePath, result2.FilePath);
        Assert.Contains("(2)", result2.FilePath, StringComparison.Ordinal);
        Assert.True(File.Exists(result1.FilePath));
        Assert.True(File.Exists(result2.FilePath));
    }

    [Fact]
    public void RejectsNonImageCapture()
    {
        string bad = Path.Combine(_temp, "bad.png");
        File.WriteAllText(bad, "not an image");
        Assert.Throws<InvalidDataException>(() => CaptureLibrary.Import(bad, new AppConfig { CaptureDirectory = _temp }));
    }

    [Fact]
    public void PortalUriMustBeFileScheme()
    {
        Assert.Equal("/tmp/a b.png", PortalScreenshotBackend.LocalPathFromUri("file:///tmp/a%20b.png"));
        Assert.Throws<ArgumentException>(() => PortalScreenshotBackend.LocalPathFromUri("https://example.com/a.png"));
        Assert.Throws<ArgumentException>(() => PortalScreenshotBackend.LocalPathFromUri("not a uri"));
    }

    [Fact]
    public void FindOnPathFindsAnExecutable()
    {
        string directory = Path.Combine(_temp, "bin");
        Directory.CreateDirectory(directory);
        string tool = Path.Combine(directory, "sharex-test-tool");
        File.WriteAllText(tool, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string? previous = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", directory);
            Assert.Equal(tool, ExternalToolCaptureBackend.FindOnPath("sharex-test-tool"));
            Assert.Null(ExternalToolCaptureBackend.FindOnPath("missing-tool"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previous);
        }
    }

    [Fact]
    public async Task SingleInstanceForwardsAndReplies()
    {
        string socket = Path.Combine(_temp, "sharex.sock");
        await using var server = SingleInstance.Start(socket, request =>
            Task.FromResult(new IpcResponse(true, $"got:{request.Command}:{request.Mode}")));

        bool forwarded = SingleInstance.TryForward(socket, new IpcRequest("capture", "region"), out IpcResponse? response);

        Assert.True(forwarded);
        Assert.NotNull(response);
        Assert.True(response!.Ok);
        Assert.Equal("got:capture:region", response.Message);
    }

    [Fact]
    public async Task SingleInstanceReplacesStaleSocket()
    {
        string socket = Path.Combine(_temp, "stale.sock");
        File.WriteAllText(socket, "stale");
        await using var server = SingleInstance.Start(socket, _ => Task.FromResult(new IpcResponse(true, "ok")));
        Assert.True(File.Exists(socket));
    }

    [Fact]
    public void ImportedCaptureIsOwnerReadWriteOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string source = CreatePng(Path.Combine(_temp, "mode.png"), 2, 2);
        AppConfig config = new()
        {
            CaptureDirectory = Path.Combine(_temp, "library"),
            FilenamePattern = "mode",
            SubfolderPattern = "",
        };

        CaptureResult result = CaptureLibrary.Import(source, config, new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(result.FilePath));
    }

    [Fact]
    public void TemporaryCleanupDeletesCacheAndPreservesOutsideFiles()
    {
        // The cleanup must remove only ShareX-owned cache/temp files. An unrelated file under
        // the system temp directory (which may be the checkout directory in CI) must survive.
        string cacheDirectory = Path.Combine(AppPaths.CacheDir, "sharex-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheDirectory);
        string cacheFile = Path.Combine(cacheDirectory, "cache-source.png");
        File.WriteAllText(cacheFile, "x");

        string outsideDirectory = Path.Combine(AppContext.BaseDirectory, "sharex-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDirectory);
        string outsideFile = Path.Combine(outsideDirectory, "keep.png");
        File.WriteAllText(outsideFile, "x");

        string ownedTemp = Path.Combine(Path.GetTempPath(), "sharex-linux-test-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllText(ownedTemp, "x");

        try
        {
            CaptureLibrary.TryDeleteTemporarySource(cacheFile);
            CaptureLibrary.TryDeleteTemporarySource(outsideFile);
            CaptureLibrary.TryDeleteTemporarySource(ownedTemp);

            Assert.False(File.Exists(cacheFile));
            Assert.True(File.Exists(outsideFile));
            Assert.False(File.Exists(ownedTemp));
        }
        finally
        {
            TryDeleteDirectory(cacheDirectory);
            TryDeleteDirectory(outsideDirectory);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string CreatePng(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(20, 40, 60, 255));
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
