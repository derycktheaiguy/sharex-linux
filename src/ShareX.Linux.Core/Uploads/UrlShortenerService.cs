using System.Net;
using System.Text;
using System.Text.Json;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Uploads;

public sealed record UrlShortenerResult(string Url, string ProviderId, string OriginalUrl);

/// <summary>
/// Explicit URL shortening with the same transport guards as uploads: HTTPS except for
/// loopback development endpoints, no redirects, bounded response bodies and deadlines.
/// The HTTP handler is injectable so providers can be tested without network access.
/// </summary>
public sealed class UrlShortenerService : IDisposable
{
    public const int MaxResponseBytes = 64 * 1024;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private const string IsGdEndpoint = "https://is.gd/create.php";
    private const string VGdEndpoint = "https://v.gd/create.php";
    private const string TinyUrlEndpoint = "https://tinyurl.com/api-create.php";

    private readonly HttpClient _client;

    public UrlShortenerService(HttpMessageHandler? handler = null)
    {
        _client = handler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            : new HttpClient(handler, disposeHandler: false);
        _client.Timeout = Timeout.InfiniteTimeSpan;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd($"ShareX-Linux/{AppInfo.Version}");
    }

    public static IReadOnlyList<string> Validate(UrlShortenerSettings? settings)
    {
        if (settings is null)
        {
            return ["No URL shortener is configured."];
        }

        return settings.Validate();
    }

    public static IReadOnlyList<string> Validate(AppConfig? config)
    {
        if (config is null)
        {
            return ["No configuration is available."];
        }

        return Validate(config.Shortener);
    }

    public Task<UrlShortenerResult> ShortenAsync(
        string url,
        AppConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        return ShortenAsync(url, config.Shortener, cancellationToken);
    }

    public Task<UrlShortenerResult> ShortenAsync(
        string url,
        string providerId,
        CancellationToken cancellationToken = default) =>
        ShortenAsync(url, new UrlShortenerSettings { Id = providerId }, cancellationToken);

    public async Task<UrlShortenerResult> ShortenAsync(
        string url,
        UrlShortenerSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        string originalUrl = ValidateTargetUrl(url);
        UrlShortenerSettings effective = settings.Clone();
        effective.Normalize();

        IReadOnlyList<string> errors = effective.Validate();
        if (errors.Count > 0)
        {
            throw new UploadException("URL shortener configuration is invalid: " + string.Join(" ", errors));
        }

        string providerId = effective.Id;
        using HttpRequestMessage request = BuildRequest(effective, originalUrl);
        Uri requestedUri = request.RequestUri
            ?? throw new UploadException("URL shortener request has no endpoint.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(effective.TimeoutSeconds, 1, 60)));

        try
        {
            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                throw new UploadException("The URL shortener redirected the request; redirects are refused.");
            }

            if (response.RequestMessage?.RequestUri is { } finalUri &&
                !SameHttpResource(requestedUri, finalUri))
            {
                throw new UploadException("The URL shortener redirected the request; redirects are refused.");
            }

            if (response.RequestMessage?.RequestUri is { } actualUri && !UrlPolicy.IsAllowed(actualUri))
            {
                throw new UploadException("The URL shortener used a non-HTTPS endpoint.");
            }

            string body = await ReadLimitedAsync(response.Content, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UploadException(
                    $"URL shortener returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            string rawResult = providerId == UrlShortenerIds.Custom
                ? ParseCustomResponse(effective.Custom, body)
                : ParseTextResponse(body);
            string resultUrl = providerId == UrlShortenerIds.Custom
                ? FormatCustomResult(effective.Custom.ResultUrlFormat, rawResult, originalUrl)
                : rawResult;

            if (!UrlPolicy.IsAllowed(resultUrl))
            {
                throw new UploadException("The URL shortener returned an invalid or insecure URL.");
            }

            return new UrlShortenerResult(resultUrl, providerId, originalUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new UploadException("URL shortening timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UploadException("Network error while shortening the URL.", ex);
        }
    }

    internal static string ValidateTargetUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new UploadException("The URL to shorten must be an absolute URL.");
        }

        if (!UrlPolicy.IsAllowed(uri))
        {
            throw new UploadException("The URL to shorten must use HTTPS (loopback HTTP is allowed).");
        }

        return uri.AbsoluteUri;
    }

    private static HttpRequestMessage BuildRequest(UrlShortenerSettings settings, string originalUrl)
    {
        if (settings.Id == UrlShortenerIds.Custom)
        {
            return BuildCustomHttpRequest(settings.Custom, originalUrl);
        }

        string endpoint = settings.Id switch
        {
            UrlShortenerIds.IsGd => IsGdEndpoint + "?format=simple&url=" + Uri.EscapeDataString(originalUrl),
            UrlShortenerIds.VGd => VGdEndpoint + "?format=simple&url=" + Uri.EscapeDataString(originalUrl),
            UrlShortenerIds.TinyUrl => TinyUrlEndpoint + "?url=" + Uri.EscapeDataString(originalUrl),
            _ => throw new UploadException("The selected URL shortener is not supported."),
        };

        Uri uri = UrlPolicy.ParseAndValidate(endpoint, nameof(settings));
        return new HttpRequestMessage(HttpMethod.Get, uri);
    }

    private static HttpRequestMessage BuildCustomHttpRequest(CustomUrlShortenerSettings custom, string originalUrl)
    {
        string endpoint = custom.Endpoint;
        bool isGet = custom.Method == "GET";

        if (isGet)
        {
            endpoint = AddQueryParameter(endpoint, custom.UrlParameterName, originalUrl);
            Uri uri = UrlPolicy.ParseAndValidate(endpoint, nameof(custom.Endpoint));
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            AddCustomHeader(request, custom);
            return request;
        }

        if (custom.BodyMode == "query")
        {
            endpoint = AddQueryParameter(endpoint, custom.UrlParameterName, originalUrl);
        }

        Uri postUri = UrlPolicy.ParseAndValidate(endpoint, nameof(custom.Endpoint));
        var post = new HttpRequestMessage(HttpMethod.Post, postUri);
        if (custom.BodyMode == "json")
        {
            string json = JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [custom.UrlParameterName] = originalUrl,
            });
            post.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        else if (custom.BodyMode == "form")
        {
            post.Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>(custom.UrlParameterName, originalUrl),
            ]);
        }

        AddCustomHeader(post, custom);
        return post;
    }

    private static string AddQueryParameter(string endpoint, string name, string value)
    {
        string separator = endpoint.Contains('?') ? "&" : "?";
        return endpoint + separator + Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value);
    }

    private static void AddCustomHeader(HttpRequestMessage request, CustomUrlShortenerSettings custom)
    {
        if (custom.HeaderName.Length == 0)
        {
            return;
        }

        if (!request.Headers.TryAddWithoutValidation(custom.HeaderName, custom.HeaderValue))
        {
            throw new UploadException("The custom shortener header could not be added to the request.");
        }
    }

    private static string ParseCustomResponse(CustomUrlShortenerSettings custom, string body)
    {
        if (custom.ResponseMode == "json")
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                JsonElement element = UploadService.SelectPath(document.RootElement, custom.ResponsePath);
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw new UploadException("The custom shortener JSON response path did not resolve to a string.");
                }

                return element.GetString()?.Trim() ?? "";
            }
            catch (JsonException ex)
            {
                throw new UploadException("The custom shortener returned invalid JSON.", ex);
            }
        }

        return ParseTextResponse(body);
    }

    private static string ParseTextResponse(string body)
    {
        string value = body.Trim()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim() ?? "";
        if (value.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            throw new UploadException("The URL shortener returned an error: " + value);
        }

        return value;
    }

    private static string FormatCustomResult(string? format, string result, string originalUrl)
    {
        string template = string.IsNullOrWhiteSpace(format) ? "$result" : format;
        return template
            .Replace("$result", result, StringComparison.OrdinalIgnoreCase)
            .Replace("$url", originalUrl, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameHttpResource(Uri left, Uri right)
    {
        if (!UrlPolicy.IsAllowed(left) || !UrlPolicy.IsAllowed(right))
        {
            return false;
        }

        return string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) &&
               left.Port == right.Port &&
               string.Equals(left.AbsolutePath, right.AbsolutePath, StringComparison.Ordinal) &&
               string.Equals(left.Query, right.Query, StringComparison.Ordinal);
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new UploadException("URL shortener response was unexpectedly large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public void Dispose() => _client.Dispose();
}