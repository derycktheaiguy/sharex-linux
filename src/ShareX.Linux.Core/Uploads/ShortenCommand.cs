using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Uploads;

/// <summary>
/// Headless implementation of <c>--shorten &lt;url&gt;</c>. It writes only the resulting URL
/// so shell callers can consume it, and never starts the GUI or performs after-upload
/// clipboard/open work.
/// </summary>
public static class ShortenCommand
{
    public const string Usage = "Usage: sharex-linux --shorten <url>";

    public static async Task<int> RunAsync(
        string? url,
        AppConfig config,
        TextWriter output,
        TextWriter error,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (string.IsNullOrWhiteSpace(url))
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            using var service = new UrlShortenerService(handler);
            UrlShortenerResult result = await service
                .ShortenAsync(url, config, cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(result.Url).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is UploadException or ArgumentException or InvalidOperationException)
        {
            await error.WriteLineAsync("URL shortening failed: " + ex.Message).ConfigureAwait(false);
            return 1;
        }
    }
}