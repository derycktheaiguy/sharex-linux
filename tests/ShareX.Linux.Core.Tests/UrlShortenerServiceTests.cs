using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;

namespace ShareX.Linux.Core.Tests;

public sealed class UrlShortenerServiceTests
{
    private const string OriginalUrl = "https://example.com/files/shot.png?x=1&y=two";

    [Theory]
    [InlineData(UrlShortenerIds.IsGd, "is.gd", "/create.php")]
    [InlineData(UrlShortenerIds.VGd, "v.gd", "/create.php")]
    [InlineData(UrlShortenerIds.TinyUrl, "tinyurl.com", "/api-create.php")]
    public async Task PublicProviders_EncodeUrlAndParseShortUrl(string providerId, string host, string path)
    {
        Uri? seenUri = null;
        var handler = new StubHandler(request =>
        {
            seenUri = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/abc\n", Encoding.UTF8, "text/plain"),
            };
        });
        using var service = new UrlShortenerService(handler);

        UrlShortenerResult result = await service.ShortenAsync(OriginalUrl, providerId);

        Assert.Equal("https://short.example/abc", result.Url);
        Assert.Equal(providerId, result.ProviderId);
        Assert.Equal(OriginalUrl, result.OriginalUrl);
        Assert.NotNull(seenUri);
        Assert.Equal(Uri.UriSchemeHttps, seenUri!.Scheme);
        Assert.Equal(host, seenUri.Host);
        Assert.Equal(path, seenUri.AbsolutePath);
        Assert.Equal(OriginalUrl, QueryValue(seenUri, "url"));
        if (providerId is UrlShortenerIds.IsGd or UrlShortenerIds.VGd)
        {
            Assert.Equal("simple", QueryValue(seenUri, "format"));
        }
    }

    [Theory]
    [InlineData(UrlShortenerIds.IsGd)]
    [InlineData(UrlShortenerIds.VGd)]
    public async Task PublicProviders_SurfaceErrorText(string providerId)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("Error: Rate limit exceeded", Encoding.UTF8, "text/plain"),
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, providerId));
        Assert.Contains("returned an error", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Rate limit exceeded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomGet_AppendsEncodedUrlAndHeader()
    {
        Uri? seenUri = null;
        string? header = null;
        var handler = new StubHandler(request =>
        {
            seenUri = request.RequestUri;
            header = request.Headers.TryGetValues("X-Api-Key", out var values) ? values.Single() : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/get"),
            };
        });
        var settings = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings
            {
                Endpoint = "https://short.example/api?token=abc",
                Method = "GET",
                UrlParameterName = "target",
                HeaderName = "X-Api-Key",
                HeaderValue = "secret",
            },
        };
        using var service = new UrlShortenerService(handler);

        UrlShortenerResult result = await service.ShortenAsync(OriginalUrl, settings);

        Assert.Equal("https://short.example/get", result.Url);
        Assert.Equal("secret", header);
        Assert.NotNull(seenUri);
        Assert.Equal("abc", QueryValue(seenUri!, "token"));
        Assert.Equal(OriginalUrl, QueryValue(seenUri!, "target"));
    }

    [Fact]
    public async Task CustomPostForm_EncodesUrlAsForm()
    {
        string? body = null;
        string? contentType = null;
        var handler = new StubHandler(async request =>
        {
            body = await request.Content!.ReadAsStringAsync();
            contentType = request.Content.Headers.ContentType?.MediaType;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/form"),
            };
        });
        var settings = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings
            {
                Endpoint = "https://short.example/api",
                Method = "POST",
                BodyMode = "form",
                UrlParameterName = "target",
            },
        };
        using var service = new UrlShortenerService(handler);

        UrlShortenerResult result = await service.ShortenAsync(OriginalUrl, settings);

        Assert.Equal("https://short.example/form", result.Url);
        Assert.Equal("application/x-www-form-urlencoded", contentType);
        Assert.NotNull(body);
        Assert.Equal(OriginalUrl, ParsePairs(body!)["target"]);
    }

    [Fact]
    public async Task CustomPostJson_SendsJsonAndParsesConfiguredPathAndResultFormat()
    {
        string? submittedUrl = null;
        string? contentType = null;
        var handler = new StubHandler(async request =>
        {
            contentType = request.Content?.Headers.ContentType?.MediaType;
            using JsonDocument json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            submittedUrl = json.RootElement.GetProperty("target").GetString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":{\"short\":\"abc123\"}}", Encoding.UTF8, "application/json"),
            };
        });
        var settings = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings
            {
                Endpoint = "https://short.example/api",
                Method = "POST",
                BodyMode = "json",
                UrlParameterName = "target",
                ResponseMode = "json",
                ResponsePath = "data.short",
                ResultUrlFormat = "https://short.example/$result",
            },
        };
        using var service = new UrlShortenerService(handler);

        UrlShortenerResult result = await service.ShortenAsync(OriginalUrl, settings);

        Assert.Equal("https://short.example/abc123", result.Url);
        Assert.Equal(OriginalUrl, submittedUrl);
        Assert.Equal("application/json", contentType);
    }

    [Fact]
    public async Task CustomPostQuery_UsesQueryWithoutBody()
    {
        HttpMethod? method = null;
        Uri? seenUri = null;
        bool hadContent = true;
        var handler = new StubHandler(request =>
        {
            method = request.Method;
            seenUri = request.RequestUri;
            hadContent = request.Content is not null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/query"),
            };
        });
        var settings = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings
            {
                Endpoint = "https://short.example/api",
                Method = "POST",
                BodyMode = "query",
                UrlParameterName = "target",
            },
        };
        using var service = new UrlShortenerService(handler);

        UrlShortenerResult result = await service.ShortenAsync(OriginalUrl, settings);

        Assert.Equal("https://short.example/query", result.Url);
        Assert.Equal(HttpMethod.Post, method);
        Assert.False(hadContent);
        Assert.Equal(OriginalUrl, QueryValue(seenUri!, "target"));
    }

    [Fact]
    public async Task CustomResultFormat_CannotProduceInsecureUrl()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("abc123"),
        });
        var settings = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings
            {
                Endpoint = "https://short.example/api",
                ResponseMode = "text",
                ResultUrlFormat = "http://short.example/$result",
            },
        };
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, settings));
        Assert.Contains("invalid or insecure", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CustomSettings_ValidateEndpointAndRestrictedHeaders()
    {
        var custom = new CustomUrlShortenerSettings
        {
            Endpoint = "https://short.example/api",
            HeaderName = "Authorization",
        };
        Assert.Empty(custom.Validate());

        foreach (string restricted in new[] { "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection" })
        {
            custom.HeaderName = restricted;
            Assert.Contains(custom.Validate(), e => e.Contains("header", StringComparison.OrdinalIgnoreCase));
        }

        custom.HeaderName = "Bad Header";
        Assert.Contains(custom.Validate(), e => e.Contains("header", StringComparison.OrdinalIgnoreCase));

        custom.HeaderName = "";
        custom.Endpoint = "http://example.com/api";
        Assert.Contains(custom.Validate(), e => e.Contains("HTTPS", StringComparison.OrdinalIgnoreCase));

        custom.Endpoint = "http://127.0.0.1:8080/api";
        Assert.Empty(custom.Validate());
    }

    [Fact]
    public async Task InvalidTargetOrEndpoint_IsRejectedBeforeSending()
    {
        bool called = false;
        var handler = new StubHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/abc"),
            };
        });
        using var service = new UrlShortenerService(handler);

        await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync("http://example.com/file", new UrlShortenerSettings()));

        var custom = new UrlShortenerSettings
        {
            Id = UrlShortenerIds.Custom,
            Custom = new CustomUrlShortenerSettings { Endpoint = "http://example.com/api" },
        };
        await Assert.ThrowsAsync<UploadException>(() => service.ShortenAsync(OriginalUrl, custom));
        Assert.False(called);
    }

    [Fact]
    public async Task RedirectStatus_IsRefused()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://evil.example/collect") },
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, UrlShortenerIds.IsGd));
        Assert.Contains("redirect", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RedirectedFinalUri_IsRefused()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.example/final"),
            Content = new StringContent("https://short.example/abc"),
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, UrlShortenerIds.IsGd));
        Assert.Contains("redirect", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReturnedNonHttpsUrl_IsRejected()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("http://evil.example/abc"),
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, UrlShortenerIds.IsGd));
        Assert.Contains("invalid or insecure", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OversizedResponse_IsRejected()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[UrlShortenerService.MaxResponseBytes + 1]),
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, UrlShortenerIds.IsGd));
        Assert.Contains("large", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Timeout = 5000)]
    public async Task Timeout_IsBoundedAndReported()
    {
        var handler = new StubHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/late"),
            };
        });
        var settings = new UrlShortenerSettings { TimeoutSeconds = 1 };
        using var service = new UrlShortenerService(handler);
        var stopwatch = Stopwatch.StartNew();

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, settings));

        stopwatch.Stop();
        Assert.Contains("timed out", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CallerCancellation_IsPropagated()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://short.example/late"),
            };
        });
        using var service = new UrlShortenerService(handler);
        cts.CancelAfter(100);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ShortenAsync(OriginalUrl, new UrlShortenerSettings(), cts.Token));
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public async Task ErrorStatus_IsReported()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("nope"),
        });
        using var service = new UrlShortenerService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(
            () => service.ShortenAsync(OriginalUrl, UrlShortenerIds.IsGd));
        Assert.Contains("500", ex.Message, StringComparison.Ordinal);
    }

    private static string? QueryValue(Uri uri, string name) =>
        ParsePairs(uri.Query.TrimStart('?')).TryGetValue(name, out string? value) ? value : null;

    private static Dictionary<string, string> ParsePairs(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = part.Split('=', 2);
            string key = WebUtility.UrlDecode(pair[0]);
            string value = pair.Length > 1 ? WebUtility.UrlDecode(pair[1]) : "";
            values[key] = value;
        }

        return values;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = (request, _) => Task.FromResult(handler(request));
        }

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = (request, _) => handler(request);
        }

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _handler(request, cancellationToken);
    }
}