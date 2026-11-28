using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Uploads;

public sealed class UploadException : Exception
{
    public UploadException(string message) : base(message)
    {
    }

    public UploadException(string message, Exception inner) : base(message, inner)
    {
    }
}

public sealed record UploadResult(string Url, string ProviderId, string ResponseSnippet);

/// <summary>
/// Multipart upload with strict endpoint, header, size and response validation.
/// The HTTP handler is injectable so the upload protocol is tested without network access.
/// </summary>
public sealed partial class UploadService : IDisposable
{
    public const int MaxResponseBytes = 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(120);
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    public UploadService(HttpMessageHandler? handler = null)
    {
        _client = handler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            : new HttpClient(handler, disposeHandler: false);
        _client.Timeout = RequestTimeout;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd($"ShareX-Linux/{AppInfo.Version}");
        _ownsClient = true;
    }

    public static IReadOnlyList<string> Validate(UploaderSettings? settings)
    {
        List<string> errors = [];
        if (settings is null)
        {
            errors.Add("No uploader is selected.");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(settings.Endpoint) || !UrlPolicy.IsAllowed(settings.Endpoint))
        {
            errors.Add("Endpoint must be HTTPS (loopback HTTP is allowed).");
        }

        if (!IsValidFieldName(settings.FieldName))
        {
            errors.Add("File field name contains invalid characters.");
        }

        if (settings.HeaderName.Length > 0 && !IsValidHeaderName(settings.HeaderName))
        {
            errors.Add("Header name is not a valid HTTP token.");
        }

        if (ContainsNewline(settings.HeaderValue))
        {
            errors.Add("Header value must not contain line breaks.");
        }

        foreach ((string key, string value) in settings.Fields)
        {
            if (!IsValidFieldName(key))
            {
                errors.Add($"Form field name '{key}' is invalid.");
            }

            if (ContainsNewline(value))
            {
                errors.Add($"Form field '{key}' must not contain line breaks.");
            }
        }

        if (settings.ResponseMode == "json" && string.IsNullOrWhiteSpace(settings.ResponsePath))
        {
            errors.Add("JSON response path is required for a JSON uploader.");
        }

        if (settings.ResponseMode is not ("text" or "json"))
        {
            errors.Add("Response mode must be 'text' or 'json'.");
        }

        if (settings.MaxFileSizeMb is < 1 or > 2048)
        {
            errors.Add("Maximum file size must be between 1 and 2048 MB.");
        }

        return errors;
    }

    public async Task<UploadResult> UploadFileAsync(
        UploaderSettings settings,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        IReadOnlyList<string> errors = Validate(settings);
        if (errors.Count > 0)
        {
            throw new UploadException("Uploader configuration is invalid: " + string.Join(" ", errors));
        }

        if (!File.Exists(filePath))
        {
            throw new UploadException("File to upload does not exist.");
        }

        var info = new FileInfo(filePath);
        long maxBytes = settings.MaxFileSizeMb * 1024L * 1024L;
        if (info.Length <= 0)
        {
            throw new UploadException("File to upload is empty.");
        }

        if (info.Length > maxBytes)
        {
            throw new UploadException($"File is larger than the {settings.MaxFileSizeMb} MB limit for this uploader.");
        }

        Uri endpoint = UrlPolicy.ParseAndValidate(settings.Endpoint, nameof(settings.Endpoint));

        using var form = new MultipartFormDataContent();
        foreach ((string key, string value) in settings.Fields)
        {
            form.Add(new StringContent(value, Encoding.UTF8), key);
        }

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var fileContent = new StreamContent(stream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        string safeFileName = SanitizeFileName(Path.GetFileName(filePath));
        form.Add(fileContent, settings.FieldName, safeFileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        if (settings.HeaderName.Length > 0)
        {
            if (!request.Headers.TryAddWithoutValidation(settings.HeaderName, settings.HeaderValue))
            {
                throw new UploadException("The configured header could not be added to the request.");
            }
        }

        try
        {
            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                throw new UploadException("The uploader redirected the request; redirects are refused.");
            }

            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null && !UrlPolicy.IsAllowed(finalUri))
            {
                throw new UploadException("The upload was sent to a non-HTTPS endpoint.");
            }

            string body = await ReadBodyWithDeadlineAsync(response.Content, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new UploadException($"Upload failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            string url = ParseResponse(settings, body);
            if (!UrlPolicy.IsAllowed(url))
            {
                throw new UploadException("The uploader did not return a valid HTTPS URL.");
            }

            string snippet = body.Length > 300 ? body[..300] : body;
            return new UploadResult(url, settings.Id, snippet);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new UploadException("Upload timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UploadException("Network error while uploading.", ex);
        }
        finally
        {
            stream.Dispose();
        }
    }

    public static string ParseResponse(UploaderSettings settings, string body)
    {
        if (string.Equals(settings.ResponseMode, "json", StringComparison.OrdinalIgnoreCase))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new UploadException("The uploader returned invalid JSON.", ex);
            }

            using (document)
            {
                JsonElement element = SelectPath(document.RootElement, settings.ResponsePath);
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw new UploadException("The JSON response path did not resolve to a string.");
                }

                return element.GetString()?.Trim() ?? "";
            }
        }

        string firstLine = body.Trim();
        int newline = firstLine.IndexOfAny(['\r', '\n']);
        if (newline >= 0)
        {
            firstLine = firstLine[..newline];
        }

        return firstLine.Trim();
    }

    public static JsonElement SelectPath(JsonElement root, string path)
    {
        JsonElement current = root;
        foreach (string rawSegment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            string segment = rawSegment;
            int bracket = segment.IndexOf('[', StringComparison.Ordinal);
            string? indexPart = null;
            if (bracket >= 0)
            {
                if (!segment.EndsWith(']'))
                {
                    throw new UploadException("Invalid JSON response path.");
                }

                indexPart = segment[(bracket + 1)..^1];
                segment = segment[..bracket];
            }

            if (segment.Length > 0)
            {
                if (current.ValueKind != JsonValueKind.Object ||
                    !current.TryGetProperty(segment, out current))
                {
                    throw new UploadException("The JSON response did not contain the configured path.");
                }
            }

            if (indexPart is not null)
            {
                if (!int.TryParse(indexPart, out int index) || current.ValueKind != JsonValueKind.Array)
                {
                    throw new UploadException("Invalid array index in the JSON response path.");
                }

                if (index < 0 || index >= current.GetArrayLength())
                {
                    throw new UploadException("The JSON response array index was out of range.");
                }

                current = current[index];
            }
        }

        return current;
    }

    private static async Task<string> ReadBodyWithDeadlineAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout);
        try
        {
            return await ReadLimitedAsync(content, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UploadException("Upload response timed out.");
        }
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new UploadException("Upload response was unexpectedly large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string SanitizeFileName(string name)
    {
        StringBuilder builder = new(name.Length);
        foreach (char c in name)
        {
            if (char.IsControl(c) || c is '"' or '\\' or '/' or '\r' or '\n')
            {
                continue;
            }

            builder.Append(c);
        }

        string result = builder.ToString().Trim();
        return result.Length == 0 ? "image.png" : result;
    }

    private static bool ContainsNewline(string? value) =>
        value is not null && (value.Contains('\r') || value.Contains('\n'));

    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    private static bool IsValidHeaderName(string name) =>
        name.Length > 0 &&
        name.Length <= 128 &&
        TokenRegex().IsMatch(name) &&
        !name.Equals("Host", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Connection", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidFieldName(string name) =>
        name.Length > 0 &&
        name.Length <= 128 &&
        !ContainsNewline(name) &&
        !name.Contains('"');

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
