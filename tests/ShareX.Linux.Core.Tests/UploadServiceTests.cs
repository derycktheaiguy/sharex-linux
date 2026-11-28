using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;

namespace ShareX.Linux.Core.Tests;

public sealed class UploadServiceTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sharex-upload-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;

    public UploadServiceTests()
    {
        Directory.CreateDirectory(_temp);
        _file = Path.Combine(_temp, "shot.png");
        File.WriteAllBytes(_file, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
    }

    private static UploaderSettings Settings(string endpoint = "https://uploads.example.com/api") => new()
    {
        Id = "test",
        Name = "Test",
        Endpoint = endpoint,
        FieldName = "file",
        MaxFileSizeMb = 5,
        ResponseMode = "text",
    };

    [Fact]
    public async Task UploadsMultipartAndParsesTextUrl()
    {
        Uri? seenUri = null;
        string? auth = null;
        string? field = null;
        string? fileName = null;
        bool sawBytes = false;

        var handler = new StubHandler(async request =>
        {
            seenUri = request.RequestUri;
            auth = request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null;
            var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
            foreach (var part in multipart)
            {
                string? name = part.Headers.ContentDisposition?.Name?.Trim('"');
                if (name == "file")
                {
                    field = name;
                    fileName = part.Headers.ContentDisposition?.FileName?.Trim('"');
                    byte[] bytes = await part.ReadAsByteArrayAsync();
                    sawBytes = bytes.Length == 11;
                }
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("https://cdn.example.com/shot.png\n", Encoding.UTF8, "text/plain"),
            };
        });

        UploaderSettings settings = Settings();
        settings.HeaderName = "Authorization";
        settings.HeaderValue = "Client-ID abc";
        using var service = new UploadService(handler);

        UploadResult result = await service.UploadFileAsync(settings, _file);

        Assert.Equal("https://cdn.example.com/shot.png", result.Url);
        Assert.Equal("test", result.ProviderId);
        Assert.Equal("https://uploads.example.com/api", seenUri?.ToString());
        Assert.Equal("Client-ID abc", auth);
        Assert.Equal("file", field);
        Assert.Equal("shot.png", fileName);
        Assert.True(sawBytes);
    }

    [Fact]
    public async Task ParsesConfiguredJsonPath()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"data\":{\"link\":\"https://i.example.com/a.png\"}}", Encoding.UTF8, "application/json"),
        });

        UploaderSettings settings = Settings();
        settings.ResponseMode = "json";
        settings.ResponsePath = "data.link";
        using var service = new UploadService(handler);

        UploadResult result = await service.UploadFileAsync(settings, _file);
        Assert.Equal("https://i.example.com/a.png", result.Url);
    }

    [Fact]
    public async Task RejectsInsecureEndpointBeforeSending()
    {
        bool called = false;
        var handler = new StubHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        UploaderSettings settings = Settings("http://example.com/upload");
        using var service = new UploadService(handler);

        await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(settings, _file));
        Assert.False(called);
    }

    [Fact]
    public void AllowsLoopbackHttp()
    {
        Assert.True(UrlPolicy.IsAllowed("http://127.0.0.1:8080/upload"));
        Assert.True(UrlPolicy.IsAllowed("http://localhost/upload"));
        Assert.True(UrlPolicy.IsAllowed("http://[::1]/upload"));
        Assert.False(UrlPolicy.IsAllowed("http://192.168.1.10/upload"));
        Assert.False(UrlPolicy.IsAllowed("https://user:pass@example.com/x"));
        Assert.False(UrlPolicy.IsAllowed("file:///etc/passwd"));
        Assert.False(UrlPolicy.IsAllowed("javascript:alert(1)"));
    }

    [Fact]
    public void RejectsHeaderInjection()
    {
        UploaderSettings settings = Settings();
        settings.HeaderName = "X-Test";
        settings.HeaderValue = "ok\r\nInjected: yes";
        Assert.NotEmpty(UploadService.Validate(settings));

        UploaderSettings badName = Settings();
        badName.HeaderName = "Bad Header";
        Assert.NotEmpty(UploadService.Validate(badName));

        UploaderSettings restricted = Settings();
        restricted.HeaderName = "Host";
        restricted.HeaderValue = "evil.example";
        Assert.NotEmpty(UploadService.Validate(restricted));
    }

    [Fact]
    public async Task EnforcesFileSizeLimit()
    {
        string big = Path.Combine(_temp, "big.bin");
        File.WriteAllBytes(big, new byte[2 * 1024 * 1024]);
        UploaderSettings settings = Settings();
        settings.MaxFileSizeMb = 1;
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        using var service = new UploadService(handler);
        UploadException ex = await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(settings, big));
        Assert.Contains("larger", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectsInvalidResultUrlAndHttpFailure()
    {
        var ftpHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("ftp://example.com/a.png"),
        });
        using var service = new UploadService(ftpHandler);
        await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(Settings(), _file));

        var errorHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("nope"),
        });
        using var failing = new UploadService(errorHandler);
        UploadException failure = await Assert.ThrowsAsync<UploadException>(() => failing.UploadFileAsync(Settings(), _file));
        Assert.Contains("500", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsOversizedResponse()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[UploadService.MaxResponseBytes + 10]),
        });
        using var service = new UploadService(handler);
        await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(Settings(), _file));
    }

    [Fact]
    public async Task RefusesRedirects()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("http://evil.example/collect") },
            Content = new StringContent(""),
        });
        using var service = new UploadService(handler);
        UploadException ex = await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(Settings(), _file));
        Assert.Contains("redirect", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Timeout = 30000)]
    public async Task UploadsToLoopbackHttpServerOverRealNetwork()
    {
        int port = GetFreePort();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        Task<bool> server = Task.Run(async () =>
        {
            System.Net.HttpListenerContext context = await listener.GetContextAsync();
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            string body = await reader.ReadToEndAsync();
            byte[] reply = Encoding.UTF8.GetBytes($"http://127.0.0.1:{port}/uploaded/shot.png");
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            context.Response.ContentLength64 = reply.Length;
            await context.Response.OutputStream.WriteAsync(reply);
            context.Response.Close();
            return body.Contains("shot.png", StringComparison.Ordinal) &&
                   body.Contains("name=file", StringComparison.Ordinal);
        });

        UploaderSettings settings = Settings($"http://127.0.0.1:{port}/upload");
        settings.FieldName = "file";
        using var service = new UploadService();
        UploadResult result = await service.UploadFileAsync(settings, _file);

        Assert.Equal($"http://127.0.0.1:{port}/uploaded/shot.png", result.Url);
        Assert.True(await server);
        listener.Stop();
    }

    private static int GetFreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void JsonPathSupportsArrays()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"files\":[{\"url\":\"https://x.example/1.png\"}]}");
        var element = UploadService.SelectPath(doc.RootElement, "files[0].url");
        Assert.Equal("https://x.example/1.png", element.GetString());
    }

    [Fact]
    public void RedactedUploaderHidesHeader()
    {
        UploaderSettings settings = Settings();
        settings.HeaderName = "Authorization";
        settings.HeaderValue = "Bearer secret";
        Assert.Equal("[redacted]", settings.ToRedacted().HeaderValue);
    }

    [Fact]
    public void ValidateRejectsIncompleteOrUnsafeSettings()
    {
        UploaderSettings jsonWithoutPath = Settings();
        jsonWithoutPath.ResponseMode = "json";
        jsonWithoutPath.ResponsePath = "";
        Assert.Contains(UploadService.Validate(jsonWithoutPath), e => e.Contains("JSON", StringComparison.OrdinalIgnoreCase));

        UploaderSettings unknownMode = Settings();
        unknownMode.ResponseMode = "xml";
        Assert.NotEmpty(UploadService.Validate(unknownMode));

        UploaderSettings fieldWithQuote = Settings();
        fieldWithQuote.FieldName = "fi\"le";
        Assert.NotEmpty(UploadService.Validate(fieldWithQuote));

        UploaderSettings badSize = Settings();
        badSize.MaxFileSizeMb = 0;
        Assert.NotEmpty(UploadService.Validate(badSize));

        UploaderSettings formKeyWithNewline = Settings();
        formKeyWithNewline.Fields["x\n"] = "v";
        Assert.NotEmpty(UploadService.Validate(formKeyWithNewline));

        UploaderSettings formValueWithNewline = Settings();
        formValueWithNewline.Fields["x"] = "a\nb";
        Assert.NotEmpty(UploadService.Validate(formValueWithNewline));
    }

    [Fact]
    public async Task JsonResponsePathFailuresAreReportedAsUploadExceptions()
    {
        async Task ExpectFailure(string body, string path)
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
            UploaderSettings settings = Settings();
            settings.ResponseMode = "json";
            settings.ResponsePath = path;
            using var service = new UploadService(handler);
            await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(settings, _file));
        }

        await ExpectFailure("{\"data\":123}", "data"); // resolves to a number, not a string
        await ExpectFailure("{\"data\":{}}", "data.missing"); // path does not exist
        await ExpectFailure("{\"files\":[]}", "files[0]"); // array index out of range
        await ExpectFailure("{\"files\":{}}", "files[0]"); // index applied to a non-array
    }

    [Fact]
    public async Task OversizedErrorResponseIsRejectedByTheResponseCap()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new ByteArrayContent(new byte[UploadService.MaxResponseBytes + 1]),
        });
        using var service = new UploadService(handler);

        UploadException ex = await Assert.ThrowsAsync<UploadException>(() => service.UploadFileAsync(Settings(), _file));
        Assert.Contains("large", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Timeout = 30000)]
    public async Task AcceptsChunkedLoopbackResponseWithoutContentLength()
    {
        int port = GetFreePort();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        Task<bool> server = Task.Run(async () =>
        {
            System.Net.HttpListenerContext context = await listener.GetContextAsync();
            string body;
            using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync();
            }

            byte[] reply = Encoding.UTF8.GetBytes($"http://127.0.0.1:{port}/chunked/shot.png\n");
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            context.Response.SendChunked = true;
            await context.Response.OutputStream.WriteAsync(reply);
            context.Response.Close();
            return body.Contains("name=file", StringComparison.Ordinal);
        });

        using var service = new UploadService();
        UploadResult result = await service.UploadFileAsync(Settings($"http://127.0.0.1:{port}/upload"), _file);

        Assert.Equal($"http://127.0.0.1:{port}/chunked/shot.png", result.Url);
        Assert.True(await server);
        listener.Stop();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = request => Task.FromResult(handler(request));
        }

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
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
