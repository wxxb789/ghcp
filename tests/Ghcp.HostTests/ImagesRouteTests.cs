using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ghcp.Kernel.RequestBody;
using Ghcp.MockUpstream;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ImagesRouteTests
{
    private const string Models = """
        {"data":[
          {"id":"image-only","supported_endpoints":["/v1/images/generations"]},
          {"id":"img-gen","supported_endpoints":["/v1/images/generations"]},
          {"id":"img-edit","supported_endpoints":["/v1/images/edits"]},
          {"id":"img.dot","supported_endpoints":["/v1/images/generations","/v1/images/edits"]},
          {"id":"img-chat","supported_endpoints":["/chat/completions"]}
        ]}
        """;

    private static readonly string ImagesJson = Encoding.UTF8.GetString(MockEndpointMap.ImagesBody);

    private static async Task<HttpResponseMessage> PostJsonAsync(
        TestApp app,
        string path,
        string body,
        string? callerRequestId = null,
        CancellationToken ct = default)
    {
        byte[] payload = Encoding.UTF8.GetBytes(body);
        var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (callerRequestId is not null)
        {
            request.Headers.TryAddWithoutValidation("x-request-id", callerRequestId);
        }

        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<HttpResponseMessage> PostRawAsync(
        TestApp app,
        string path,
        string body,
        string? contentType,
        CancellationToken ct = default)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static string GenerationBody(string model, string extra = "") =>
        $$"""{"model":"{{model}}","prompt":"draw a cat"{{extra}}}""";

    private static Dictionary<string, string> Diagnostics() => new(StringComparer.Ordinal)
    {
        ["x-request-id"] = "mock-correlation-0001",
        ["retry-after"] = "5",
        ["x-github-request-id"] = "gh-0014a",
        ["x-ratelimit-remaining"] = "42",
        ["x-ratelimit-limit"] = "100",
    };

    private static Dictionary<string, string> SseHeaders() => new(StringComparer.Ordinal)
    {
        ["Content-Type"] = "text/event-stream",
    };

    private static async Task<string> ReadToMarkerAsync(Stream stream, string marker, CancellationToken ct)
    {
        var bytes = new MemoryStream();
        byte[] buffer = new byte[256];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct);
            await Assert.That(read).IsGreaterThan(0);
            bytes.Write(buffer, 0, read);
            string text = Encoding.UTF8.GetString(bytes.ToArray());
            if (text.Contains(marker, StringComparison.Ordinal))
            {
                return text;
            }
        }
    }

    [Test]
    public async Task GenerationResolvesAndRewritesModel(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        const string body = """{"model":"img-dot","prompt":"draw","n":1,"extra":{"keep":1}}""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/generations", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ImagesJson);
        UpstreamRequestCapture.CapturedRequest upstream = capture.One(MockEndpointMap.ImagesGenerationsPath);
        await Assert.That(upstream.Text)
            .IsEqualTo("""{"model":"img.dot","prompt":"draw","n":1,"extra":{"keep":1}}""");
        await Assert.That(upstream.Header("content-type") ?? string.Empty).StartsWith("application/json");
        await Assert.That(upstream.Header("X-Initiator")).IsEqualTo("user");
    }

    [Test]
    public async Task GenerationContentTypeErrorsMatchReference(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        foreach (string contentType in new[] { "text/plain", "application/x-www-form-urlencoded", "application/xml" })
        {
            using HttpResponseMessage response = await PostRawAsync(
                app, "/v1/images/generations", GenerationBody("img-gen"), contentType, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(400).Because(contentType);
            await Assert.That(await response.Content.ReadAsStringAsync(ct))
                .IsEqualTo("""{"error":{"message":"Content-Type must be application/json.","type":"invalid_request_error","param":"body"}}""")
                .Because(contentType);
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task GenerationContentTypeMissingExactError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        using HttpResponseMessage response = await PostRawAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), contentType: null, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"Content-Type must be application/json.","type":"invalid_request_error","param":"body"}}""");
    }

    [Test]
    public async Task GenerationMalformedJsonExactError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        using HttpResponseMessage response = await PostRawAsync(
            app, "/v1/images/generations", "{", "application/json", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"The request body must be valid JSON.","type":"invalid_request_error","param":"body"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task GenerationMinimalJsonForwardsFieldsPreserved(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        const string body =
            """{"model":"image-only","prompt":"a cat","size":"1024x1024","quality":"high","response_format":"b64_json","n":2,"stream":false}""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/generations", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(capture.One(MockEndpointMap.ImagesGenerationsPath).Text).IsEqualTo(body);
    }

    [Test]
    public async Task GenerationEndpointNotAdvertisedRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-edit"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"The selected model does not advertise /v1/images/generations.","type":"invalid_request_error","param":"model"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task EditJsonResolvesAndRewritesModel(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        const string body =
            """{"model":"img-dot","prompt":"edit this","images":[{"image_url":"https://example.test/a.png"}],"size":"512x512","unknown":{"z":true}}""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/edits", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ImagesJson);
        await Assert.That(capture.One(MockEndpointMap.ImagesEditsPath).Text)
            .IsEqualTo("""{"model":"img.dot","prompt":"edit this","images":[{"image_url":"https://example.test/a.png"}],"size":"512x512","unknown":{"z":true}}""");
    }

    [Test]
    public async Task EditJsonOmittedModelSkipsCatalogAndGate(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        app.Control.ResetPathCounts();
        const string body =
            """{"prompt":"edit this","images":[{"image_url":"https://example.test/a.png"}]}""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/edits", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(0);
        await Assert.That(capture.One(MockEndpointMap.ImagesEditsPath).Text).IsEqualTo(body);
    }

    [Test]
    public async Task EditJsonNullModelSkipsCatalogAndGate(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        app.Control.ResetPathCounts();
        const string body =
            """{"model":null,"prompt":"edit this","images":[{"file_id":"file-1"}]}""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/edits", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(0);
        await Assert.That(capture.One(MockEndpointMap.ImagesEditsPath).Text).IsEqualTo(body);
    }

    [Test]
    public async Task EditJsonMissingAdvertisedEndpointRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostJsonAsync(
            app,
            "/v1/images/edits",
            """{"model":"img-gen","prompt":"edit","images":[{"image_url":"https://example.test/a.png"}]}""",
            ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"The selected model does not advertise /v1/images/edits.","type":"invalid_request_error","param":"model"}}""");
    }

    [Test]
    public async Task CapacityRetryReplaysButFiveHundredDoesNot(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            jitter: static () => 0,
            modelsBody: Models);
        app.Control.ResetPathCounts();
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath,
            Capacity(529, retryAfter: "0"),
            new MockScriptStep(Body: ImagesJson),
            Capacity(500, retryAfter: "0"));

        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> plausibleRetry = PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), ct: ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using (HttpResponseMessage retried = await plausibleRetry.WaitAsync(ct))
        {
            await Assert.That((int)retried.StatusCode).IsEqualTo(200);
            await Assert.That(await retried.Content.ReadAsStringAsync(ct)).IsEqualTo(ImagesJson);
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(2);
        using HttpResponseMessage fatal = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), ct: ct);
        await Assert.That((int)fatal.StatusCode).IsEqualTo(500);
        await Assert.That(await fatal.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"source busy","type":"upstream_error"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(3);
    }

    [Test]
    public async Task GenerationStreamForwardsFramesAndHoldsLease(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        const string first = "id: 1\nevent: image\ndata: {\"data\":[{\"b64_json\":\"a\"}]}\n\n";
        const string expected = first + "data: line1\ndata: line2\n\nevent: done\ndata: \n\n";
        MockScriptGate hold = app.Control.ScriptGate("stream-hold");
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(
            Headers: SseHeaders(),
            Body: first + "data: line1\ndata: line2\n\nevent: done\n\n",
            AfterBodyGate: "stream-hold"));
        Task<HttpResponseMessage> pending = PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen", ",\"stream\":true"), ct: ct);
        try
        {
            await hold.Entered.WaitAsync(ct);
            hold.Release();
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
            await Assert.That(response.Headers.CacheControl?.NoCache).IsTrue();
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(expected);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(1);
        }
        finally
        {
            hold.Release();
        }
    }

    [Test]
    public async Task GenerationStreamTimeoutEmitsTimeoutError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            upstreamTimeoutSeconds: 3);
        const string first = "id: 1\nevent: image\ndata: {\"data\":[{\"b64_json\":\"a\"}]}\n\n";
        MockScriptGate gate = app.Control.ScriptGate("stream-timeout-gate");
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(
            Headers: SseHeaders(),
            Body: first,
            AfterBodyGate: "stream-timeout-gate"));
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen", ",\"stream\":true"), ct: ct);
        try
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            string prefix = await ReadToMarkerAsync(stream, "\n\n", ct);
            await Assert.That(prefix).IsEqualTo(first);
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            string rest = await new StreamReader(stream).ReadToEndAsync(ct);
            await Assert.That(rest).IsEqualTo(
                "event: error\ndata: {\"error\":{\"type\":\"timeout_error\",\"message\":\"Upstream image request timed out.\"}}\n\n");
        }
        finally
        {
            gate.Release();
        }
    }

    [Test]
    public async Task GenerationStreamFailureEmitsServerError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        const string first = "id: 1\nevent: image\ndata: {\"data\":[{\"b64_json\":\"a\"}]}\n\n";
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                {
                    if (request.RequestUri?.AbsolutePath == MockEndpointMap.ImagesGenerationsPath)
                    {
                        var upstream = new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StreamContent(new FailingFrameStream(first)),
                        };
                        upstream.Content.Headers.TryAddWithoutValidation("Content-Type", "text/event-stream");
                        return Task.FromResult(upstream);
                    }

                    return invoker.SendAsync(request, token);
                });
            });
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen", ",\"stream\":true"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        string prefix = await ReadToMarkerAsync(stream, "\n\n", ct);
        await Assert.That(prefix).IsEqualTo(first);
        string rest = await new StreamReader(stream).ReadToEndAsync(ct);
        await Assert.That(rest).IsEqualTo(
            "event: error\ndata: {\"error\":{\"type\":\"server_error\",\"message\":\"Upstream image stream failed.\"}}\n\n");
    }

    [Test]
    public async Task GenerationStreamClientAbortReleasesUpstream(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        MockScriptGate gate = app.Control.ScriptGate("stream-abort-gate");
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(Gate: "stream-abort-gate"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen", ",\"stream\":true"), ct: client.Token);
        try
        {
            await gate.Entered.WaitAsync(ct);
            await client.CancelAsync();
            try
            {
                using HttpResponseMessage response = await pending.WaitAsync(ct);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or HttpRequestException)
            {
            }

            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(1);
            using HttpResponseMessage next = await PostJsonAsync(
                app, "/v1/images/generations", GenerationBody("img-gen"), ct: ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test]
    public async Task SuccessCopiesDiagnosticHeaders(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(
            Headers: Diagnostics(),
            Body: ImagesJson));
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), callerRequestId: "caller-0014a", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ImagesJson);
        await Assert.That(response.Headers.GetValues("x-request-id").Single()).IsEqualTo("caller-0014a");
        await Assert.That(response.Headers.GetValues("retry-after").Single()).IsEqualTo("5");
        await Assert.That(response.Headers.GetValues("x-github-request-id").Single()).IsEqualTo("gh-0014a");
        await Assert.That(response.Headers.GetValues("x-ratelimit-remaining").Single()).IsEqualTo("42");
        await Assert.That(response.Headers.GetValues("x-ratelimit-limit").Single()).IsEqualTo("100");
        await Assert.That(response.Headers.GetValues("x-request-id").Single())
            .IsNotEqualTo("mock-correlation-0001");
    }

    [Test]
    public async Task UpstreamErrorCopiesDiagnosticsAndStatus(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        const string upstreamError = """{"error":{"message":"slow down","type":"rate_limit_error"}}""";
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(
            Status: 429,
            Headers: Diagnostics(),
            Body: upstreamError));
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), callerRequestId: "caller-0014a", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(429);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(upstreamError);
        await Assert.That(response.Headers.GetValues("x-request-id").Single()).IsEqualTo("caller-0014a");
        await Assert.That(response.Headers.GetValues("retry-after").Single()).IsEqualTo("5");
        await Assert.That(response.Headers.GetValues("x-github-request-id").Single()).IsEqualTo("gh-0014a");
        await Assert.That(response.Headers.GetValues("x-ratelimit-remaining").Single()).IsEqualTo("42");
        await Assert.That(response.Headers.GetValues("x-request-id").Single())
            .IsNotEqualTo("mock-correlation-0001");
    }

    [Test]
    public async Task InvalidUpstreamJsonBecomesFiveHundred(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.SetScript(MockEndpointMap.ImagesGenerationsPath, new MockScriptStep(Body: "not-json"));
        using HttpResponseMessage response = await PostJsonAsync(
            app, "/v1/images/generations", GenerationBody("img-gen"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"upstream response body is not valid JSON","type":"error"}}""");
    }

    [Test]
    public async Task BodyCapsBoundJsonAndMultipart(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Models);
        app.Control.ResetPathCounts();
        byte[] json = Encoding.UTF8.GetBytes(GenerationBody("img-gen"));
        var jsonContent = new ByteArrayContent(json);
        jsonContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        jsonContent.Headers.ContentLength = RequestLimits.JsonBytes + 1L;
        using (var jsonRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/images/generations") { Content = jsonContent })
        using (HttpResponseMessage jsonResponse = await app.Client.SendAsync(jsonRequest, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            await Assert.That((int)jsonResponse.StatusCode).IsEqualTo(413);
            await Assert.That(await jsonResponse.Content.ReadAsStringAsync(ct))
                .IsEqualTo("""{"error":{"message":"Request body too large.","type":"invalid_request_error"}}""");
        }

        byte[] multipart = "--b\r\nContent-Disposition: form-data; name=\"prompt\"\r\n\r\np\r\n--b--\r\n"u8.ToArray();
        var multipartContent = new ByteArrayContent(multipart);
        multipartContent.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");
        multipartContent.Headers.ContentLength = RequestLimits.MultipartImageBytes + 1L;
        using (var multipartRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/images/edits") { Content = multipartContent })
        using (HttpResponseMessage multipartResponse = await app.Client.SendAsync(multipartRequest, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            await Assert.That((int)multipartResponse.StatusCode).IsEqualTo(413);
            await Assert.That(await multipartResponse.Content.ReadAsStringAsync(ct))
                .IsEqualTo("""{"error":{"message":"Request body too large.","type":"invalid_request_error"}}""");
        }

        var betweenContent = new ByteArrayContent(multipart);
        betweenContent.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=b");
        betweenContent.Headers.ContentLength = RequestLimits.JsonBytes + 8L * 1024 * 1024;
        using (var betweenRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/images/edits") { Content = betweenContent })
        using (HttpResponseMessage betweenResponse = await app.Client.SendAsync(betweenRequest, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            await Assert.That((int)betweenResponse.StatusCode).IsEqualTo(400);
            await Assert.That(await betweenResponse.Content.ReadAsStringAsync(ct))
                .IsEqualTo("""{"error":{"message":"At least one image file is required.","type":"invalid_request_error","param":"image"}}""");
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesGenerationsPath)).IsEqualTo(0);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ImagesEditsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task GenerationJsonUnknownFieldsPreserved(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Models,
            wrapPrimary: capture.Wrap);
        const string body =
            """{ "model" : "image-only", "prompt":"p", "unknown" : {"a": 1e3, "u":"\u0041"}, "array":[1,true,null] }""";
        using HttpResponseMessage response = await PostJsonAsync(app, "/v1/images/generations", body, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(capture.One(MockEndpointMap.ImagesGenerationsPath).Text).IsEqualTo(body);
    }

    private sealed class FailingFrameStream(string firstFrame) : Stream
    {
        private readonly byte[] _first = Encoding.UTF8.GetBytes(firstFrame);
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset >= _first.Length)
            {
                return ValueTask.FromException<int>(new IOException("upstream stream failed"));
            }

            int count = Math.Min(buffer.Length, _first.Length - _offset);
            _first.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return ValueTask.FromResult(count);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
