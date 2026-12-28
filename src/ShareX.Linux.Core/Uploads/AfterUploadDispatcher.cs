using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Uploads;

public sealed class AfterUploadContext
{
    public string Url { get; set; } = "";
    public string Provider { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string? ShortenedUrl { get; set; }
}

public sealed class AfterUploadDispatchResult
{
    public string OriginalUrl { get; set; } = "";
    public string? ShortenedUrl { get; set; }
    public string ResultUrl { get; set; } = "";
    public string Provider { get; set; } = "";
    public string? ClipboardText { get; set; }
    public string? OpenedTarget { get; set; }
    public bool Copied { get; set; }
    public bool Opened { get; set; }
    public bool ShortenAttempted { get; set; }
    public List<string> Warnings { get; set; } = [];
}

/// <summary>Expands the Windows-style placeholders used by after-upload formats.</summary>
public static class AfterUploadFormatter
{
    public const string DefaultFormat = "$result";

    public static string Format(string? format, AfterUploadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Format(format, context.Url, context.Provider, context.FilePath, context.ShortenedUrl);
    }

    public static string Format(
        string? format,
        string? originalUrl,
        string? provider,
        string? filePath,
        string? shortenedUrl = null)
    {
        string template = string.IsNullOrWhiteSpace(format) ? DefaultFormat : format;
        string path = filePath ?? "";
        string directory = Path.GetDirectoryName(path) ?? "";
        string folderName = directory.Length == 0
            ? ""
            : Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string result = string.IsNullOrWhiteSpace(shortenedUrl) ? originalUrl ?? "" : shortenedUrl!;

        // Longest names first so $filename does not consume the start of $filenamenoext.
        return template
            .Replace("$filenamenoext", Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
            .Replace("$filename", Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)
            .Replace("$folderpath", directory, StringComparison.OrdinalIgnoreCase)
            .Replace("$foldername", folderName, StringComparison.OrdinalIgnoreCase)
            .Replace("$filepath", path, StringComparison.OrdinalIgnoreCase)
            .Replace("$shorturl", shortenedUrl ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("$result", result, StringComparison.OrdinalIgnoreCase)
            .Replace("$provider", provider ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("$url", originalUrl ?? "", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Runs configured after-upload work. Shortening is always performed first when selected,
/// so both CopyUrl and OpenUrl see the same $result. Failures are reported as warnings;
/// an upload that already succeeded is never converted into a failure.
/// </summary>
public static class AfterUploadDispatcher
{
    public static Task<AfterUploadDispatchResult> RunAsync(
        AppConfig config,
        string originalUrl,
        string provider,
        string filePath,
        Func<string, Task> copyAsync,
        Func<string, Task> openAsync,
        UrlShortenerService? shortenerService = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(
            config,
            new AfterUploadContext { Url = originalUrl, Provider = provider, FilePath = filePath },
            copyAsync,
            openAsync,
            shortenerService,
            cancellationToken);

    public static Task<AfterUploadDispatchResult> RunAsync(
        AppConfig config,
        UploadResult uploadResult,
        string filePath,
        Func<string, Task> copyAsync,
        Func<string, Task> openAsync,
        UrlShortenerService? shortenerService = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uploadResult);
        return RunAsync(
            config,
            new AfterUploadContext
            {
                Url = uploadResult.Url,
                Provider = uploadResult.ProviderId,
                FilePath = filePath,
            },
            copyAsync,
            openAsync,
            shortenerService,
            cancellationToken);
    }

    public static async Task<AfterUploadDispatchResult> RunAsync(
        AppConfig config,
        AfterUploadContext context,
        Func<string, Task> copyAsync,
        Func<string, Task> openAsync,
        UrlShortenerService? shortenerService = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(copyAsync);
        ArgumentNullException.ThrowIfNull(openAsync);
        cancellationToken.ThrowIfCancellationRequested();

        List<AfterUploadAction> actions = config.AfterUploadChain ?? [];
        string? shortenedUrl = string.IsNullOrWhiteSpace(context.ShortenedUrl) ? null : context.ShortenedUrl;
        var result = new AfterUploadDispatchResult
        {
            OriginalUrl = context.Url,
            ShortenedUrl = shortenedUrl,
            Provider = context.Provider,
            ResultUrl = string.IsNullOrWhiteSpace(shortenedUrl) ? context.Url : shortenedUrl!,
        };

        if (actions.Contains(AfterUploadAction.ShortenUrl))
        {
            result.ShortenAttempted = true;
            UrlShortenerService? owned = null;
            try
            {
                UrlShortenerService service = shortenerService ?? (owned = new UrlShortenerService());
                UrlShortenerResult shortened = await service
                    .ShortenAsync(context.Url, config, cancellationToken)
                    .ConfigureAwait(false);
                shortenedUrl = shortened.Url;
                result.ShortenedUrl = shortened.Url;
                result.ResultUrl = shortened.Url;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
            {
                result.Warnings.Add($"URL shortening failed: {ex.Message} Using the original URL.");
                result.ShortenedUrl = null;
                result.ResultUrl = context.Url;
                shortenedUrl = null;
            }
            finally
            {
                owned?.Dispose();
            }
        }

        AfterUploadContext formattingContext = new()
        {
            Url = context.Url,
            Provider = context.Provider,
            FilePath = context.FilePath,
            ShortenedUrl = shortenedUrl,
        };

        foreach (AfterUploadAction action in actions)
        {
            if (action == AfterUploadAction.ShortenUrl)
            {
                continue;
            }

            if (action == AfterUploadAction.CopyUrl)
            {
                string text = AfterUploadFormatter.Format(config.Shortener.ClipboardFormat, formattingContext);
                try
                {
                    await copyAsync(text).ConfigureAwait(false);
                    result.Copied = true;
                    result.ClipboardText = text;
                }
                catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
                {
                    result.Warnings.Add("Copying the upload result failed: " + ex.Message);
                }
            }
            else if (action == AfterUploadAction.OpenUrl)
            {
                string target = AfterUploadFormatter.Format(config.Shortener.OpenUrlFormat, formattingContext);
                try
                {
                    await openAsync(target).ConfigureAwait(false);
                    result.Opened = true;
                    result.OpenedTarget = target;
                }
                catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
                {
                    result.Warnings.Add("Opening the upload result failed: " + ex.Message);
                }
            }
        }

        return result;
    }

    private static bool IsCallerCancellation(Exception ex, CancellationToken cancellationToken) =>
        ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
}