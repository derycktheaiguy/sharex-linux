using System.Diagnostics;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Capture;

/// <summary>Keeps unfinished recordings private and publishes completed recordings locally.</summary>
public sealed class RecordingService
{
    /// <summary>Enumerates ALSA capture devices usable with ffmpeg's alsa input (e.g. "hw:2,0").</summary>
    public static IReadOnlyList<string> EnumerateAlsaCaptureDevices() =>
        FfmpegRecordingBackend.EnumerateAlsaCaptureDevices();

    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);
    private const long MaxOutputBytes = 2L * 1024 * 1024 * 1024; // 2 GB
    private readonly Func<AppConfig> _config;
    private readonly HistoryStore _history;
    private readonly IRecordingBackend _backend;
    private readonly TimeSpan _maxDuration;
    private readonly long _maxOutputBytes;
    private int _active;

    public RecordingService(Func<AppConfig> config, HistoryStore history)
        : this(config, history, new FfmpegRecordingBackend()) { }

    internal RecordingService(Func<AppConfig> config, HistoryStore history, IRecordingBackend backend,
        TimeSpan? maxDuration = null, long maxOutputBytes = MaxOutputBytes)
    {
        _config = config;
        _history = history;
        _backend = backend;
        _maxDuration = maxDuration ?? MaxDuration;
        _maxOutputBytes = maxOutputBytes;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_maxDuration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_maxOutputBytes);
    }

    public string? UnavailableReason => _backend.UnavailableReason;

    /// <param name="format">Container and codec to use for the entire session.</param>
    /// <param name="stopRequested">A task completed by the Stop action; cancellation instead discards the recording.</param>
    /// <param name="target">What to record: the full screen or a selected region.</param>
    /// <param name="onStarted">Notification from the encoder thread once frames are being written.</param>
    /// <param name="cancellationToken">Cancels startup, recording, or finalization before publication.</param>
    public async Task<HistoryEntry> RecordAsync(RecordingFormat format, RecordingTarget target,
        Task stopRequested, Action onStarted, CancellationToken cancellationToken = default)
    {
        string extension = format switch
        {
            RecordingFormat.Mp4 => "mp4",
            RecordingFormat.Gif => "gif",
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            throw new RecordingException("A recording is already in progress.");
        }

        string? stage = null;
        using var durationLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var elapsed = Stopwatch.StartNew();
        bool DeadlineReached() => durationLimit.IsCancellationRequested || elapsed.Elapsed >= _maxDuration;
        void CheckDeadline()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DeadlineReached()) throw new OperationCanceledException(durationLimit.Token);
        }
        RecordingException SizeLimitError() =>
            new($"Recording reached the size limit ({_maxOutputBytes:N0} bytes) and was discarded.");

        try
        {
            durationLimit.CancelAfter(_maxDuration);
            cancellationToken.ThrowIfCancellationRequested();
            AppConfig config = _config();
            string root = Path.GetFullPath(config.ResolveCaptureDirectory());
            string subfolderPattern = config.SubfolderPattern;
            string filenamePattern = config.FilenamePattern;
            int historyLimit = config.HistoryLimit;
            DateTimeOffset started = DateTimeOffset.Now;
            string? destination = null;
            int width = 0;
            int height = 0;

            string StageOutput(int frameWidth, int frameHeight)
            {
                CheckDeadline();
                width = frameWidth;
                height = frameHeight;
                destination = Path.Combine(root, FilenamePattern.BuildRelativePath(subfolderPattern, filenamePattern,
                    extension, started, width, height));
                string directory = Path.GetDirectoryName(destination)!;
                CaptureLibrary.CreateDestinationDirectory(root, directory);
                string privateDirectory = Path.Combine(directory, ".sharex-recording-" + Guid.NewGuid().ToString("N"));
                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(privateDirectory);
                }
                else
                {
                    Directory.CreateDirectory(privateDirectory, PrivateFile | UnixFileMode.UserExecute);
                }

                return stage = Path.Combine(privateDirectory, "pending." + extension);
            }

            try
            {
                await _backend.RecordAsync(format, target, StageOutput, _maxOutputBytes, stopRequested, onStarted, durationLimit.Token)
                    .ConfigureAwait(false);
            }
            catch (RecordingException)
            {
                CheckDeadline();
                // ffmpeg can finish on its own when -fs is reached, before the UI sends Stop.
                if (stage is not null && new FileInfo(stage) is { Exists: true } output && output.Length >= _maxOutputBytes)
                    throw SizeLimitError();
                throw;
            }
            CheckDeadline();
            if (!stopRequested.IsCompletedSuccessfully || stage is null || destination is null || !File.Exists(stage))
            {
                throw new RecordingException("No finalized recording was produced.");
            }

            long size = new FileInfo(stage).Length;
            // -fs is a muxer limit, not a hard byte quota; the final packet/trailer can overshoot.
            if (size >= _maxOutputBytes) throw SizeLimitError();
            if (size == 0)
            {
                throw new RecordingException("No finalized recording was produced.");
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(stage, PrivateFile);
            }

            CheckDeadline();
            string published = Publish(stage, destination);
            try
            {
                CheckDeadline();
                return _history.Add(new HistoryEntry
                {
                    FilePath = published,
                    Width = width,
                    Height = height,
                    SizeBytes = size,
                    RecordingFormat = format,
                }, historyLimit);
            }
            catch
            {
                File.Delete(published);
                throw;
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && DeadlineReached())
        {
            throw new RecordingException($"Recording reached the duration limit ({_maxDuration:c}) and was discarded.", ex);
        }
        finally
        {
            try
            {
                if (stage is not null)
                {
                    // Clean only this session. A matching name cannot establish ownership or
                    // liveness after a crash, so startup intentionally leaves remnants alone.
                    CaptureLibrary.TryDeleteStagedFile(stage);
                }
            }
            finally
            {
                Volatile.Write(ref _active, 0);
            }
        }
    }

    private static string Publish(string source, string destination)
    {
        // Staging is next to the final file, so no cross-device copy can expose partial media.
        string directory = Path.GetDirectoryName(destination)!;
        for (int i = 1; i < 10_000; i++)
        {
            string candidate = i == 1 ? destination : Path.Combine(directory,
                $"{Path.GetFileNameWithoutExtension(destination)} ({i}){Path.GetExtension(destination)}");
            try
            {
                File.Move(source, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
        }

        throw new IOException("Could not find a unique recording file name.");
    }
}
