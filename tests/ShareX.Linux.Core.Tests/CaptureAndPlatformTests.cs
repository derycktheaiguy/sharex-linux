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
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(result.FilePath));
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
    public async Task ConcurrentImportsSkipOccupiedNamesAndPreserveEveryCapture()
    {
        var config = new AppConfig { CaptureDirectory = _temp, FilenamePattern = "same", SubfolderPattern = "library" };
        string directory = Path.Combine(_temp, "library");
        Directory.CreateDirectory(directory);
        string existing = Path.Combine(directory, "same.png");
        File.WriteAllText(existing, "keep");
        Directory.CreateDirectory(Path.Combine(directory, "same (2).png"));
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(directory, "same (3).png"), Path.Combine(_temp, "missing.png"));

        string[] sources = Enumerable.Range(1, 8)
            .Select(i => CreatePng(Path.Combine(_temp, $"source-{i}.png"), i, 2)).ToArray();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CaptureResult>[] imports = sources.Select(async source =>
        {
            await start.Task;
            return CaptureLibrary.Import(source, config);
        }).ToArray();
        start.SetResult();
        CaptureResult[] results = await Task.WhenAll(imports);

        Assert.Equal(results.Length, results.Select(result => result.FilePath).Distinct().Count());
        foreach ((string source, CaptureResult result) in sources.Zip(results))
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(result.FilePath));
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(directory), path => path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CrossFilesystemImportPublishesByRenamingCompleteSiblingStage()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;

        string source = CreatePng(Path.Combine(_temp, "source.png"), 8, 4);
        string library = Path.Combine("/dev/shm", $"sharex-import-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(library, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string destination = Path.Combine(library, "shot.png");
            var publication = new TaskCompletionSource<FileSystemEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var watcher = new FileSystemWatcher(library);
            void Observe(object sender, FileSystemEventArgs e)
            {
                if (e.FullPath == destination) publication.TrySetResult(e);
            }

            watcher.Created += Observe;
            watcher.Renamed += Observe;
            watcher.EnableRaisingEvents = true;
            var config = new AppConfig { CaptureDirectory = library, FilenamePattern = "shot", SubfolderPattern = "" };
            CaptureResult result = CaptureLibrary.Import(source, config);

            var published = Assert.IsType<RenamedEventArgs>(await publication.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(library, Path.GetDirectoryName(published.OldFullPath));
            Assert.Equal(destination, result.FilePath);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(destination));
            Assert.Equal(destination, Assert.Single(Directory.GetFileSystemEntries(library)));
        }
        finally
        {
            if (File.Exists(Path.Combine(library, "shot.png"))) File.Delete(Path.Combine(library, "shot.png"));
            Directory.Delete(library);
        }
    }

    [Fact]
    public void FailedPublicationRemovesOnlyItsOwnStagingFile()
    {
        if (!OperatingSystem.IsLinux()) return;

        string source = CreatePng(Path.Combine(_temp, "source.png"), 2, 2);
        string existing = Path.Combine(_temp, ".sharex-import-unrelated.tmp");
        File.WriteAllText(existing, "keep");
        var config = new AppConfig { CaptureDirectory = _temp, FilenamePattern = new string('é', 150), SubfolderPattern = "" };

        Assert.Throws<IOException>(() => CaptureLibrary.Import(source, config));

        Assert.True(File.Exists(source));
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Equal(new[] { existing, source }, Directory.GetFileSystemEntries(_temp).Order().ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScreenshotAndRecordingRejectLinkedDestinationAncestors(bool dangling)
    {
        if (OperatingSystem.IsWindows()) return;

        string library = Path.Combine(_temp, "library");
        string outside = Path.Combine(_temp, "outside");
        Directory.CreateDirectory(library);
        if (!dangling) Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(library, "linked"), outside);
        string source = CreatePng(Path.Combine(_temp, "source.png"), 2, 2);
        var config = new AppConfig { CaptureDirectory = library, FilenamePattern = "shot", SubfolderPattern = "linked/nested" };
        var history = new HistoryStore(Path.Combine(_temp, "history.json"));
        var recording = new RecordingService(() => config, history, new StageProbeBackend());

        await Assert.ThrowsAsync<IOException>(() => recording.RecordAsync(RecordingFormat.Mp4,
            RecordingTarget.Fullscreen(2, 2), Task.CompletedTask, () => { }));
        Assert.Throws<IOException>(() => CaptureLibrary.Import(source, config));

        Assert.Empty(history.Entries);
        Assert.True(File.Exists(source));
        if (dangling) Assert.False(Directory.Exists(outside));
        else Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void ConfiguredLibraryRootItselfMayBeLinked()
    {
        if (OperatingSystem.IsWindows()) return;

        string target = Path.Combine(_temp, "target");
        string root = Path.Combine(_temp, "library");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(root, target);
        string source = CreatePng(Path.Combine(_temp, "source.png"), 2, 2);
        var config = new AppConfig { CaptureDirectory = root, FilenamePattern = "shot", SubfolderPattern = "nested" };

        CaptureLibrary.Import(source, config);

        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(target, "nested", "shot.png")));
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

        try
        {
            CaptureLibrary.TryDeleteTemporarySource(cacheFile);
            CaptureLibrary.TryDeleteTemporarySource(outsideFile);

            Assert.False(File.Exists(cacheFile));
            Assert.True(File.Exists(outsideFile));
        }
        finally
        {
            TryDeleteDirectory(cacheDirectory);
            TryDeleteDirectory(outsideDirectory);
        }
    }

    [Theory]
    [InlineData("sharex-linux-", true)]
    [InlineData("sharex-linux-", false)]
    [InlineData("sharex-x11-", true)]
    [InlineData("sharex-x11-", false)]
    public async Task CaptureServiceCleansPrivateStageAfterImportSuccessOrFailure(string prefix, bool validPng)
    {
        string staging = CreatePrivateScreenshotDirectory(prefix);
        string source = Path.Combine(staging, "capture.png");
        try
        {
            if (validPng) CreatePng(source, 2, 2);
            else File.WriteAllText(source, "not an image");

            AppConfig config = new() { CaptureDirectory = _temp, CaptureBackend = CaptureBackend.Portal };
            var service = new CaptureService(() => config, portal: new StagedBackend(source));
            if (validPng)
            {
                CaptureResult result = await service.CaptureAsync(CaptureMode.Fullscreen);
                Assert.True(File.Exists(result.FilePath));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => service.CaptureAsync(CaptureMode.Fullscreen));
            }

            Assert.False(Directory.Exists(staging));
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    [Theory]
    [InlineData("sharex-linux-")]
    [InlineData("sharex-x11-")]
    public void ScreenshotCleanupPreservesExtraContentsAndRejectsLinkedContainers(string prefix)
    {
        string staging = CreatePrivateScreenshotDirectory(prefix);
        string source = Path.Combine(staging, "capture.png");
        string extra = Path.Combine(staging, "extra.txt");
        string link = Path.Combine(Path.GetTempPath(), $"{prefix}{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(source, "frame");
            File.WriteAllText(extra, "keep");
            CaptureLibrary.TryDeleteTemporarySource(extra);
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, staging);
                CaptureLibrary.TryDeleteTemporarySource(Path.Combine(link, "capture.png"));
                Assert.True(File.Exists(source));
                Directory.Delete(link);

                UnixFileMode privateMode = File.GetUnixFileMode(staging);
                File.SetUnixFileMode(staging, privateMode | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                CaptureLibrary.TryDeleteTemporarySource(source);
                Assert.True(File.Exists(source));
                File.SetUnixFileMode(staging, privateMode);
            }

            CaptureLibrary.TryDeleteTemporarySource(source);
            Assert.False(File.Exists(source));
            Assert.Equal("keep", File.ReadAllText(extra));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(staging, recursive: true);
        }
    }

    [Fact]
    public void AtomicStagingIsPrivateAtOpenBeforeAnyWrite()
    {
        if (OperatingSystem.IsWindows()) return;

        string path = Path.Combine(_temp, "new-stage");
        using FileStream file = AtomicFile.OpenPrivateNew(path);
        Assert.Equal(0, file.Length);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    private static string CreatePrivateScreenshotDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private sealed class StagedBackend(string source) : ICaptureBackend
    {
        public string Name => "test-stage";

        public Task<string> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken) => Task.FromResult(source);
    }

    private sealed class StageProbeBackend : IRecordingBackend
    {
        public string? UnavailableReason => null;

        public Task RecordAsync(RecordingFormat format, RecordingTarget target, Func<int, int, string> stageOutput,
            long maxOutputBytes, Task stopRequested, Action onStarted, CancellationToken cancellationToken)
        {
            stageOutput(2, 2);
            throw new InvalidOperationException("Recording staging was unexpectedly allowed.");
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
