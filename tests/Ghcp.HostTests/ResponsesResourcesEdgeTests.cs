using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ResponsesResources;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Hosting;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.ResponsesParitySupport;

namespace Ghcp.HostTests;

public sealed class ResponsesResourcesEdgeTests
{
    [Test, Timeout(10_000)]
    public async Task ResourceSuccessKeepsUpstreamBytesAndSurrogatePropertyNames(CancellationToken ct)
    {
        foreach (string body in new[]
        {
            "{ \"id\" : \"resp_1\", \"status\" : \"completed\", \"output\" : [] }",
            """{"\uD800":1,"id":"resp_1"}""",
        })
        {
            await using TestApp app = await HostFixture.StartAsync(
                wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(200, body))));
            using HttpResponseMessage response = await app.Client.GetAsync("/responses/resp_1", ct);
            byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(body);
            await Assert.That(actual.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(body))).IsTrue()
                .Because($"{body} -> {Encoding.UTF8.GetString(actual)}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResourceRouteValueFallbackDoesNotDoubleDecodeResponseId(CancellationToken ct)
    {
        Uri? captured = null;
        var upstream = new HostCatalogHandler(request =>
        {
            captured = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"resp%20x","object":"response","status":"completed","output":[]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });
        var dispatcher = new UpstreamDispatcher(
            new HostCatalogFactory(upstream),
            CopilotHeaders.FallbackEditorVersion);
        var handler = new ResponsesResourcesHandler(
            HostRuntimeFixture.Accessor(new EdgeBearerSource(), dispatcher: dispatcher));
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature
        {
            Protocol = "HTTP/1.1",
            Scheme = "http",
            Method = "GET",
            Path = "/responses/resp%20x",
            PathBase = string.Empty,
            QueryString = string.Empty,
            RawTarget = string.Empty,
        });
        context.Request.Method = "GET";
        context.Request.Path = "/responses/resp%20x";
        context.Request.RouteValues["responseId"] = "resp%20x";
        context.Response.Body = new MemoryStream();
        context.RequestAborted = ct;

        await handler.HandleRetrieveAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(captured).IsNotNull();
        await Assert.That(captured!.PathAndQuery).IsEqualTo("/responses/resp%2520x");

        Uri? secondCaptured = null;
        upstream = new HostCatalogHandler(request =>
        {
            secondCaptured = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"resp%2Fx","object":"response","status":"completed","output":[]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });
        dispatcher = new UpstreamDispatcher(
            new HostCatalogFactory(upstream),
            CopilotHeaders.FallbackEditorVersion);
        handler = new ResponsesResourcesHandler(
            HostRuntimeFixture.Accessor(new EdgeBearerSource(), dispatcher: dispatcher));
        context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/responses/resp%2Fx";
        context.Request.RouteValues["responseId"] = "resp%2Fx";
        context.Response.Body = new MemoryStream();
        context.RequestAborted = ct;

        await handler.HandleRetrieveAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(secondCaptured).IsNotNull();
        await Assert.That(secondCaptured!.PathAndQuery).IsEqualTo("/responses/resp%252Fx");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidPercentResponseIdReturns400WithoutUpstreamCall(CancellationToken ct)
    {
        int calls = 0;
        var upstream = new HostCatalogHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
        });
        var dispatcher = new UpstreamDispatcher(
            new HostCatalogFactory(upstream),
            CopilotHeaders.FallbackEditorVersion);
        var handler = new ResponsesResourcesHandler(
            HostRuntimeFixture.Accessor(new EdgeBearerSource(), dispatcher: dispatcher));
        foreach (string rawPath in new[] { "/responses/resp_%FF", "/responses/resp_%C0%AF", "/responses/resp_%ZZ" })
        {
            var context = new DefaultHttpContext();
            context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature
            {
                Protocol = "HTTP/1.1",
                Scheme = "http",
                Method = "GET",
                Path = rawPath,
                PathBase = string.Empty,
                QueryString = string.Empty,
                RawTarget = rawPath,
            });
            context.Request.Method = "GET";
            context.Request.Path = rawPath;
            context.Response.Body = new MemoryStream();
            context.RequestAborted = ct;

            await handler.HandleRetrieveAsync(context);

            await Assert.That(context.Response.StatusCode).IsEqualTo(400).Because(rawPath);
            using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo("Response id is required.").Because(rawPath);
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("param").GetString())
                .IsEqualTo("response_id").Because(rawPath);
        }

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task KestrelRejectsEncodedFixedSegmentsAndInvalidIds(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var options = new GhcpRuntimeOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(mock.Url.EndsWith('/') ? mock.Url : mock.Url + "/"),
            ConfigureSocketsHandler = OutboundGuard.Configure,
            ConsoleOut = TextWriter.Null,
            ConsoleError = TextWriter.Null,
        };

        WebApplication app = await GhcpApplication.CreateAsync(
            options,
            builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
            CancellationToken.None);
        try
        {
            await app.StartAsync(ct);
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            int port = new Uri(address).Port;
            mock.Control.ResetPathCounts();

            const string createBody = """{"model":"gpt-4.1","input":"hi"}""";
            foreach (string path in new[] { "/re%73ponses", "/v1/%4Dessages", "/responses/input_%74okens", "/responses/%69nput_tokens" })
            {
                string response = await SendRawHttpAsync(
                    port,
                    BuildRawRequest(port, "POST", path, createBody),
                    ct);
                (int status, string body) = ParseRawHttpResponse(response);
                await Assert.That(status).IsEqualTo(404).Because(path + ": " + response);
                await Assert.That(body.Contains("not_found_error", StringComparison.Ordinal)).IsTrue().Because(path + ": " + body);
            }

            foreach (string path in new[] { "/responses/resp_a/input_%69tems", "/v1/responses/resp_a/input_%69tems" })
            {
                string response = await SendRawHttpAsync(
                    port,
                    BuildRawRequest(port, "GET", path),
                    ct);
                (int status, string body) = ParseRawHttpResponse(response);
                await Assert.That(status).IsEqualTo(404).Because(path + ": " + response);
                await Assert.That(body.Contains("not_found_error", StringComparison.Ordinal)).IsTrue().Because(path + ": " + body);
            }

            foreach (string path in new[] { "/responses/resp_%FF", "/responses/resp_%C0%AF", "/responses/resp_%ZZ" })
            {
                string response = await SendRawHttpAsync(
                    port,
                    BuildRawRequest(port, "GET", path),
                    ct);
                (int status, string body) = ParseRawHttpResponse(response);
                await Assert.That(status).IsEqualTo(400).Because(path + ": " + response);
                await Assert.That(body.Contains("Response id is required.", StringComparison.Ordinal)).IsTrue().Because(path + ": " + body);
                await Assert.That(body.Contains("\"param\":\"response_id\"", StringComparison.Ordinal)).IsTrue().Because(path + ": " + body);
            }

            await Assert.That(mock.Control.GetPathCount("/responses")).IsEqualTo(0);
            await Assert.That(mock.Control.GetPathCount("/responses/input_tokens")).IsEqualTo(0);
            await Assert.That(mock.Control.GetPathCount("/v1/messages")).IsEqualTo(0);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a/input_items")).IsEqualTo(0);

            string unicode = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "GET", "/responses/resp_%E4%B8%AD"),
                ct);
            await Assert.That(unicode.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue().Because(unicode);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_%E4%B8%AD")).IsEqualTo(1);

            string encodedDynamic = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "GET", "/responses/resp_%69nput_items"),
                ct);
            await Assert.That(encodedDynamic.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue().Because(encodedDynamic);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_input_items")).IsEqualTo(1);
        }
        finally
        {
            await app.StopAsync(ct);
            await app.DisposeAsync();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PostInputTokensRequiresOrdinalCaseAndNeverCallsUpstream(CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(
            wrapPrimary: RespondResponses(
                (_, _) => Task.FromResult(JsonResponse(200, """{"object":"response.input_tokens","input_tokens":1}""")),
                () => Interlocked.Increment(ref calls)));
        foreach (string path in new[] { "/responses/INPUT_TOKENS", "/v1/responses/INPUT_TOKENS", "/v1/responses/Input_Tokens/" })
        {
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, path, """{"input":"hi"}""");
            string actual = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(404).Because(path + ": " + actual);
            using JsonDocument document = JsonDocument.Parse(actual);
            await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo("not_found_error").Because(path);
        }

        await Assert.That(calls).IsEqualTo(0);

        foreach (string path in new[] { "/responses/INPUT_TOKENS", "/v1/responses/RESP_X" })
        {
            int forwarded = 0;
            await using TestApp forwardApp = await HostFixture.StartAsync(
                wrapPrimary: RespondResponses(
                    (_, _) => Task.FromResult(JsonResponse(200, """{"id":"resp","object":"response","status":"completed","output":[]}""")),
                    () => Interlocked.Increment(ref forwarded)));
            using HttpResponseMessage response = await forwardApp.Client.GetAsync(path, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(path);
            await Assert.That(forwarded).IsEqualTo(1).Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task KestrelRawTargetPercentEncodedAndAbsoluteFormIdsForwardCorrectly(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var options = new GhcpRuntimeOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(mock.Url.EndsWith('/') ? mock.Url : mock.Url + "/"),
            ConfigureSocketsHandler = OutboundGuard.Configure,
            ConsoleOut = TextWriter.Null,
            ConsoleError = TextWriter.Null,
        };

        WebApplication app = await GhcpApplication.CreateAsync(
            options,
            builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
            CancellationToken.None);
        try
        {
            await app.StartAsync(ct);
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            int port = new Uri(address).Port;
            using var handler = new SocketsHttpHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

            using HttpResponseMessage retrieve = await client.GetAsync(
                $"http://127.0.0.1:{port}/responses/resp_a%2Fb",
                ct);
            await Assert.That((int)retrieve.StatusCode).IsEqualTo(200)
                .Because(await retrieve.Content.ReadAsStringAsync(ct));
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb")).IsEqualTo(1);

            using HttpResponseMessage inputItems = await client.GetAsync(
                $"http://127.0.0.1:{port}/v1/responses/resp_a%2Fb/input_items",
                ct);
            await Assert.That((int)inputItems.StatusCode).IsEqualTo(200)
                .Because(await inputItems.Content.ReadAsStringAsync(ct));
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb/input_items")).IsEqualTo(1);

            using HttpResponseMessage delete = await client.DeleteAsync(
                $"http://127.0.0.1:{port}/responses/resp_a%2Fb",
                ct);
            await Assert.That((int)delete.StatusCode).IsEqualTo(200)
                .Because(await delete.Content.ReadAsStringAsync(ct));
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb")).IsEqualTo(2);

            string absolute = await SendRawHttpAsync(
                port,
                $"GET http://127.0.0.1:{port}/responses/resp_a%2Fb HTTP/1.1\r\n"
                + $"Host: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
                ct);
            await Assert.That(absolute.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(absolute);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb")).IsEqualTo(3);

            string absoluteDoubleEncoded = await SendRawHttpAsync(
                port,
                $"GET http://127.0.0.1:{port}/responses/resp_a%252Fb HTTP/1.1\r\n"
                + $"Host: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
                ct);
            await Assert.That(absoluteDoubleEncoded.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(absoluteDoubleEncoded);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%252Fb")).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a/b")).IsEqualTo(0);
        }
        finally
        {
            await app.StopAsync(ct);
            await app.DisposeAsync();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task KestrelEncodedSlashesAndWrongMethodsMatchElysiaRoutes(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var options = new GhcpRuntimeOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(mock.Url.EndsWith('/') ? mock.Url : mock.Url + "/"),
            ConfigureSocketsHandler = OutboundGuard.Configure,
            ConsoleOut = TextWriter.Null,
            ConsoleError = TextWriter.Null,
        };

        WebApplication app = await GhcpApplication.CreateAsync(
            options,
            builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
            CancellationToken.None);
        try
        {
            await app.StartAsync(ct);
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            int port = new Uri(address).Port;
            mock.Control.ResetPathCounts();

            string doubleSlash = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "GET", "/responses/resp_a%2Fb%2Fc"),
                ct);
            await Assert.That(doubleSlash.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(doubleSlash);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb%2Fc")).IsEqualTo(1);

            string onlySlash = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "GET", "/responses/%2F"),
                ct);
            await Assert.That(onlySlash.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(onlySlash);
            await Assert.That(mock.Control.GetPathCount("/responses/%2F")).IsEqualTo(1);

            string rootInputItems = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "GET", "/responses/resp_a%2Fb/input_items"),
                ct);
            await Assert.That(rootInputItems.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(rootInputItems);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb/input_items")).IsEqualTo(1);

            string absoluteInputItems = await SendRawHttpAsync(
                port,
                $"GET http://127.0.0.1:{port}/responses/resp_a%2Fb/input_items HTTP/1.1\r\n"
                + $"Host: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
                ct);
            await Assert.That(absoluteInputItems.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(absoluteInputItems);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb/input_items")).IsEqualTo(2);

            string absoluteDelete = await SendRawHttpAsync(
                port,
                $"DELETE http://127.0.0.1:{port}/responses/resp_a%2Fb HTTP/1.1\r\n"
                + $"Host: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
                ct);
            await Assert.That(absoluteDelete.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue()
                .Because(absoluteDelete);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb")).IsEqualTo(1);

            string wrongMethod = await SendRawHttpAsync(
                port,
                BuildRawRequest(port, "POST", "/responses/resp_a%2Fb/input_items", "{}"),
                ct);
            (int wrongStatus, string wrongBody) = ParseRawHttpResponse(wrongMethod);
            await Assert.That(wrongStatus).IsEqualTo(404).Because(wrongMethod);
            await Assert.That(wrongBody.Contains("not_found_error", StringComparison.Ordinal)).IsTrue()
                .Because(wrongBody);
            await Assert.That(mock.Control.GetPathCount("/responses/resp_a%2Fb/input_items")).IsEqualTo(2);

            string optionsAsterisk = await SendRawHttpAsync(
                port,
                $"OPTIONS * HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n",
                ct);
            (int optionsStatus, string optionsBody) = ParseRawHttpResponse(optionsAsterisk);
            await Assert.That(optionsStatus).IsEqualTo(404).Because(optionsAsterisk);
            await Assert.That(optionsBody.Contains("not_found_error", StringComparison.Ordinal)).IsTrue()
                .Because(optionsBody);
        }
        finally
        {
            await app.StopAsync(ct);
            await app.DisposeAsync();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NotFoundEnvelopeAcceptsNonSlashDialectPath(CancellationToken ct)
    {
        foreach (string dialectPath in new[] { "*", "responses", "http://example.test/responses" })
        {
            var context = new DefaultHttpContext();
            context.Request.Path = "/v1/messages";
            context.Response.Body = new MemoryStream();
            context.RequestAborted = ct;

            await UnknownRouteEndpoint.WriteNotFoundAsync(context, dialectPath);

            await Assert.That(context.Response.StatusCode).IsEqualTo(404).Because(dialectPath);
            using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo("not_found_error").Because(dialectPath);
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo(UnknownRouteEndpoint.NotFoundMessage).Because(dialectPath);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task<string> SendRawHttpAsync(int port, string requestText, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        await using NetworkStream stream = client.GetStream();
        byte[] request = Encoding.ASCII.GetBytes(requestText);
        await stream.WriteAsync(request, ct);
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        return await reader.ReadToEndAsync(ct);
    }

    private static string BuildRawRequest(int port, string method, string path, string? body = null)
    {
        var builder = new StringBuilder();
        builder.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
        builder.Append("Host: 127.0.0.1:").Append(port).Append("\r\nConnection: close\r\n");
        if (body is null)
        {
            builder.Append("\r\n");
        }
        else
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            builder.Append("Content-Type: application/json\r\nContent-Length: ")
                .Append(bytes.Length.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n\r\n")
                .Append(body);
        }

        return builder.ToString();
    }

    private static (int Status, string Body) ParseRawHttpResponse(string response)
    {
        int lineEnd = response.IndexOf("\r\n", StringComparison.Ordinal);
        string statusLine = lineEnd >= 0 ? response[..lineEnd] : response;
        string[] fields = statusLine.Split(' ');
        int status = fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : -1;
        int headerEnd = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string body = headerEnd >= 0 ? response[(headerEnd + 4)..] : string.Empty;
        return (status, body);
    }

    private sealed class EdgeBearerSource : IUpstreamBearerSource
    {
        public string? CurrentToken => "test-token";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(
                new Uri("https://copilot.api.test/"),
                "test-token",
                DateTimeOffset.UtcNow.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
