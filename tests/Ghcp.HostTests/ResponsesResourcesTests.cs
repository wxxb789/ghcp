using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.CodecTests;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ResponsesResources;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class ResponsesResourcesTests
{
    private static readonly FrozenSet<string> RetriesZero = new[]
    {
        "input-items-upstream-empty-error",
        "input-tokens-upstream-empty-error",
        "retrieve-upstream-empty-error",
        "retrieve-upstream-text",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly string[] FixtureSuffixes =
    [
        ".upstream.json",
        ".oracle.json",
        ".expected.json",
    ];

    private static readonly string[] KnownMethods = ["POST", "GET", "DELETE"];

    public static IEnumerable<string> ResourceCaseNames()
    {
        string directory = FixtureDirectory();
        foreach (string file in Directory.GetFiles(directory, "*.request.json").Order(StringComparer.Ordinal))
        {
            yield return Path.GetFileName(file)[..^".request.json".Length];
        }
    }

    private static string FixtureDirectory() =>
        Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ResponsesResources");

    [Test, MethodDataSource(nameof(ResourceCaseNames)), Timeout(10_000)]
    public async Task ResourceFixtureMatchesOracleAndGhcpContract(string caseName, CancellationToken ct)
    {
        string directory = FixtureDirectory();
        using JsonDocument requestDoc = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".request.json"), ct));
        using JsonDocument upstreamDoc = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".upstream.json"), ct));
        using JsonDocument oracleDoc = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct));
        using JsonDocument expectedDoc = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".expected.json"), ct));
        JsonElement request = requestDoc.RootElement;
        JsonElement upstream = upstreamDoc.RootElement;
        JsonElement oracle = oracleDoc.RootElement;
        JsonElement expected = expectedDoc.RootElement;
        bool regenerated = expected.TryGetProperty("upstreamCalls", out JsonElement expectedCalls);
        QueueFixtureClock timing = QueueFixtureClock.Open(directory, caseName, regenerated, RetriesZero.Contains(caseName));

        string mode = upstream.GetProperty("mode").GetString()!;
        int upstreamCalls = 0;
        CapturedUpstream? captured = null;
        int? upstreamStatus = null;
        string? upstreamContentType = null;
        string upstreamBody = string.Empty;
        Dictionary<string, string> upstreamHeaders = [];
        if (mode == "response")
        {
            upstreamStatus = upstream.GetProperty("status").GetInt32();
            upstreamContentType = upstream.TryGetProperty("contentType", out JsonElement ctProp) ? ctProp.GetString() : null;
            upstreamBody = upstream.TryGetProperty("body", out JsonElement bodyProp) && bodyProp.ValueKind == JsonValueKind.String
                ? bodyProp.GetString()!
                : string.Empty;
            upstreamHeaders = ReadStringMap(upstream, "headers");
        }

        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: timing.Clock,
            jitter: () => timing.Random,
            upstreamQueueMaxRetries: timing.MaxRetries,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler(async (message, cancellationToken) =>
                {
                    string path = message.RequestUri?.AbsolutePath ?? string.Empty;
                    if (!path.StartsWith("/responses", StringComparison.Ordinal))
                    {
                        return await invoker.SendAsync(message, cancellationToken);
                    }

                    Interlocked.Increment(ref upstreamCalls);
                    Dictionary<string, string> requestHeaders = [];
                    foreach (KeyValuePair<string, IEnumerable<string>> header in message.Headers)
                    {
                        requestHeaders[header.Key.ToLowerInvariant()] = string.Join(",", header.Value);
                    }

                    string? requestBody = null;
                    if (message.Content is not null)
                    {
                        foreach (KeyValuePair<string, IEnumerable<string>> header in message.Content.Headers)
                        {
                            requestHeaders[header.Key.ToLowerInvariant()] = string.Join(",", header.Value);
                        }

                        if (message.Method != HttpMethod.Get && message.Method != HttpMethod.Delete)
                        {
                            requestBody = await message.Content.ReadAsStringAsync(cancellationToken);
                        }
                    }

                    string query = message.RequestUri?.Query ?? string.Empty;
                    string pathAndQuery = message.RequestUri is null
                        ? path
                        : message.RequestUri.OriginalString.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            ? message.RequestUri.PathAndQuery
                            : path + query;
                    captured = new CapturedUpstream(
                        message.Method.Method,
                        pathAndQuery,
                        requestHeaders,
                        requestBody,
                        message.RequestUri?.OriginalString ?? string.Empty);

                    if (mode == "timeout")
                    {
                        throw new TaskCanceledException("fixture timeout");
                    }

                    if (mode == "refused")
                    {
                        throw new HttpRequestException("Connection refused (fixture)");
                    }

                    var response = new HttpResponseMessage((HttpStatusCode)upstreamStatus!.Value);
                    byte[] bytes = Encoding.UTF8.GetBytes(upstreamBody);
                    response.Content = new ByteArrayContent(bytes);
                    if (upstreamContentType is not null)
                    {
                        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upstreamContentType);
                    }

                    foreach ((string name, string value) in upstreamHeaders)
                    {
                        response.Headers.TryAddWithoutValidation(name, value);
                    }

                    return response;
                });
            });

        string method = request.GetProperty("method").GetString()!;
        string requestPath = request.GetProperty("path").GetString()!;
        Dictionary<string, string> requestHeaders = ReadStringMap(request, "headers");
        string? fixtureBody = request.TryGetProperty("body", out JsonElement fixtureBodyProp)
            && fixtureBodyProp.ValueKind == JsonValueKind.String
            ? fixtureBodyProp.GetString()
            : null;

        using var message = new HttpRequestMessage(new HttpMethod(method), new Uri("http://localhost" + requestPath));
        if (fixtureBody is not null)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(fixtureBody));
            string contentType = requestHeaders.TryGetValue("content-type", out string? declared) ? declared : "application/json";
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            message.Content = content;
        }

        foreach ((string name, string value) in requestHeaders)
        {
            if (!string.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase))
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using HttpResponseMessage response = await timing.SendAsync(app.Client, message, ct);
        byte[] actualBytes = await response.Content.ReadAsByteArrayAsync(ct);
        string actualText = Encoding.UTF8.GetString(actualBytes);
        int expectedStatus = expected.GetProperty("status").GetInt32();
        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus)
            .Because($"{caseName}: {response.StatusCode} {actualText}");

        string? expectedContentType = expected.TryGetProperty("contentType", out JsonElement expectedCt)
            && expectedCt.ValueKind == JsonValueKind.String
            ? expectedCt.GetString()
            : null;
        if (expectedContentType is not null)
        {
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo(expectedContentType)
                .Because(caseName);
        }

        List<string> deltaIds = ReadDeltaIds(expected);
        foreach (string delta in deltaIds)
        {
            await Assert.That(DeltaIds.ResponsesResources.Contains(delta)).IsTrue().Because($"{caseName}: {delta}");
        }

        Dictionary<string, string> expectedHeaders = ReadStringMap(expected, "headers");
        foreach ((string name, string value) in expectedHeaders)
        {
            if (string.Equals(name, "x-request-id", StringComparison.OrdinalIgnoreCase))
            {
                string? caller = requestHeaders.FirstOrDefault(
                    pair => string.Equals(pair.Key, "x-request-id", StringComparison.OrdinalIgnoreCase)).Value;
                string? actualCorrelation = ReadHeader(response, name);
                await Assert.That(actualCorrelation).IsNotNull().Because($"{caseName}: x-request-id");
                if (!string.IsNullOrEmpty(caller))
                {
                    await Assert.That(actualCorrelation).IsEqualTo(caller).Because($"{caseName}: x-request-id caller");
                }
                else
                {
                    await Assert.That(Guid.TryParse(actualCorrelation, out _)).IsTrue()
                        .Because($"{caseName}: x-request-id uuid {actualCorrelation}");
                }

                await Assert.That(actualCorrelation).IsNotEqualTo(value).Because($"{caseName}: upstream x-request-id leaked");
                continue;
            }

            await Assert.That(ReadHeader(response, name)).IsEqualTo(value).Because($"{caseName}: header {name}");
        }

        string expectedText = expected.GetProperty("body").GetString()!;
        string oracleText = oracle.GetProperty("body").GetString()!;
        if (regenerated)
        {
            await Assert.That(actualText).IsEqualTo(expectedText).Because(caseName);
            await Assert.That(actualText).IsEqualTo(oracleText).Because(caseName);
            await Assert.That(expectedStatus).IsEqualTo(oracle.GetProperty("status").GetInt32()).Because(caseName);
            await Assert.That(upstreamCalls).IsEqualTo(oracle.GetProperty("upstreamCalls").GetInt32()).Because(caseName);
            await Assert.That(ReadHeader(response, "retry-after")).IsEqualTo(ReadStringMap(oracle, "headers")["retry-after"]).Because(caseName);
        }
        else if (deltaIds.Contains("responses-response-bytes"))
        {
            await Assert.That(actualBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expectedText))).IsTrue()
                .Because($"{caseName}: verbatim bytes expected {expectedText} got {actualText}");
        }
        else if (deltaIds.Contains("runtime-error-message"))
        {
            string blankActual = BlankErrorMessage(actualText);
            string blankExpected = BlankErrorMessage(expectedText);
            string blankOracle = BlankErrorMessage(oracleText);
            await Assert.That(blankActual).IsEqualTo(blankExpected).Because(caseName);
            await Assert.That(blankActual).IsEqualTo(blankOracle).Because(caseName);
            await Assert.That(ActualErrorMessage(actualText)).IsNotEmpty().Because(caseName);
        }
        else
        {
            await Assert.That(CanonicalEqual(actualText, expectedText)).IsTrue()
                .Because($"{caseName}: actual {actualText} expected {expectedText}");
            if (deltaIds.Count == 0)
            {
                await Assert.That(CanonicalEqual(oracleText, expectedText)).IsTrue().Because(caseName);
            }
        }

        foreach (JsonElement delta in expected.GetProperty("deltas").EnumerateArray())
        {
            string deltaId = delta.GetProperty("id").GetString()!;
            await Assert.That(DeltaIds.ResponsesResources.Contains(deltaId)).IsTrue().Because($"{caseName}: {deltaId}");
            JsonNode patched = ApplyPatch(JsonNode.Parse(SnapshotJson(oracle))!, delta.GetProperty("patch"));
            JsonNode expectedNode = JsonNode.Parse(SnapshotJson(expected))!;
            await Assert.That(CanonicalNode(patched)).IsEqualTo(CanonicalNode(expectedNode))
                .Because($"{caseName}: response delta {deltaId}");
        }

        int callCount = regenerated ? expectedCalls.GetInt32() : expected.GetProperty("expectUpstreamCall").GetBoolean() ? 1 : 0;
        await Assert.That(upstreamCalls).IsEqualTo(callCount).Because($"{caseName}: upstream calls");
        JsonElement expectedUpstream = expected.GetProperty("upstream");
        if (expectedUpstream.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        await Assert.That(captured).IsNotNull().Because($"{caseName}: captured upstream request");
        CapturedUpstream call = captured!;
        await Assert.That(call.Method).IsEqualTo(expectedUpstream.GetProperty("method").GetString()).Because(caseName);
        await Assert.That(call.PathAndQuery).IsEqualTo(expectedUpstream.GetProperty("pathAndQuery").GetString())
            .Because($"{caseName}: upstream url {call.OriginalUrl}");
        Dictionary<string, string> expectedRequestHeaders = ReadStringMap(expectedUpstream, "headers");
        foreach ((string name, string value) in expectedRequestHeaders)
        {
            await Assert.That(call.Headers.TryGetValue(name, out string? actual) ? actual : null)
                .IsEqualTo(value).Because($"{caseName}: upstream header {name}");
        }

        await Assert.That(call.Headers.ContainsKey("x-initiator")).IsFalse().Because($"{caseName}: no initiator");
        await Assert.That(call.Headers.ContainsKey("copilot-vision-request")).IsFalse().Because($"{caseName}: no vision");

        string? expectedUpstreamBody = expectedUpstream.GetProperty("body").GetString();
        if (expectedUpstreamBody is null)
        {
            await Assert.That(call.Body).IsNull().Because(caseName);
        }
        else
        {
            await Assert.That(CanonicalEqual(call.Body!, expectedUpstreamBody)).IsTrue()
                .Because($"{caseName}: upstream body {call.Body}");
        }

        JsonElement upstreamOracle = expected.GetProperty("upstreamOracle");
        if (upstreamOracle.ValueKind == JsonValueKind.Object && expected.GetProperty("upstreamDeltas").GetArrayLength() > 0)
        {
            JsonNode upstreamNode = JsonNode.Parse(upstreamOracle.GetRawText())!;
            if (upstreamNode["body"] is JsonValue bodyValue && bodyValue.TryGetValue(out string? oracleBody))
            {
                upstreamNode["body"] = JsonNode.Parse(oracleBody);
            }

            foreach (JsonElement delta in expected.GetProperty("upstreamDeltas").EnumerateArray())
            {
                string deltaId = delta.GetProperty("id").GetString()!;
                await Assert.That(DeltaIds.ResponsesResources.Contains(deltaId)).IsTrue().Because($"{caseName}: upstream delta {deltaId}");
                upstreamNode = ApplyPatch(upstreamNode, delta.GetProperty("patch"));
            }

            JsonNode expectedNode = JsonNode.Parse(expectedUpstream.GetRawText())!;
            if (expectedNode["body"] is JsonValue expectedBodyValue && expectedBodyValue.TryGetValue(out string? expectedBody))
            {
                expectedNode["body"] = JsonNode.Parse(expectedBody);
            }

            await Assert.That(CanonicalNode(upstreamNode)).IsEqualTo(CanonicalNode(expectedNode))
                .Because($"{caseName}: upstream delta");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResourceRoutesMapRootV1AndTrailingSlash(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(QueueFixtureClock.Start));
        var cases = new (HttpMethod Method, string Path, string? Body)[]
        {
            (HttpMethod.Post, "/responses/input_tokens", """{"input":"hi"}"""),
            (HttpMethod.Post, "/v1/responses/input_tokens/", """{"input":"hi"}"""),
            (HttpMethod.Get, "/responses/resp_x", null),
            (HttpMethod.Get, "/v1/responses/resp_x/", null),
            (HttpMethod.Get, "/responses/resp_x/input_items", null),
            (HttpMethod.Get, "/v1/responses/resp_x/input_items/", null),
            (HttpMethod.Delete, "/responses/resp_x", null),
            (HttpMethod.Delete, "/v1/responses/resp_x/", null),
        };
        foreach ((HttpMethod method, string path, string? body) in cases)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage response = await app.Client.SendAsync(request, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(method + " " + path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WrongMethodsAndUnknownResponsesPathsReturn404OpenAiEnvelope(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(QueueFixtureClock.Start));
        var cases = new (HttpMethod Method, string Path, string? Body)[]
        {
            (HttpMethod.Get, "/responses", null),
            (HttpMethod.Put, "/v1/responses", """{"model":"gpt-4.1","input":"hi"}"""),
            (HttpMethod.Post, "/v1/responses/resp_x", """{}"""),
            (HttpMethod.Post, "/v1/responses/resp_x/cancel", """{}"""),
            (HttpMethod.Post, "/v1/responses/compact", """{}"""),
            (HttpMethod.Get, "/V1/Responses", null),
            (HttpMethod.Get, "/v1/responses//", null),
            (HttpMethod.Get, "/api/v1/responses", null),
            (HttpMethod.Post, "/responses/resp_x/input_items", """{}"""),
            (HttpMethod.Delete, "/responses/resp_x/input_items", null),
        };
        foreach ((HttpMethod method, string path, string? body) in cases)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage response = await app.Client.SendAsync(request, ct);
            string actual = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(404).Because(method + " " + path + ": " + actual);
            using JsonDocument document = JsonDocument.Parse(actual);
            await Assert.That(document.RootElement.TryGetProperty("type", out _)).IsFalse()
                .Because(method + " " + path + ": " + actual);
            await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo("not_found_error").Because(path);
            await Assert.That(document.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo("Unknown endpoint. Check the request path.").Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResourceUnauthorizedIsReplayedOnce(CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(QueueFixtureClock.Start), wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, cancellationToken) =>
            {
                if (message.RequestUri?.AbsolutePath == "/responses/resp_1" && message.Method == HttpMethod.Get)
                {
                    int call = Interlocked.Increment(ref calls);
                    if (call == 1)
                    {
                        var unauthorized = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                        unauthorized.Content = new StringContent(
                            """{"message":"rejected"}""",
                            Encoding.UTF8,
                            "application/json");
                        return unauthorized;
                    }

                    var ok = new HttpResponseMessage(HttpStatusCode.OK);
                    ok.Content = new StringContent(
                        """{"id":"resp_1","object":"response","status":"completed","output":[]}""",
                        Encoding.UTF8,
                        "application/json");
                    return ok;
                }

                return await invoker.SendAsync(message, cancellationToken);
            });
        });

        using HttpResponseMessage response = await app.Client.GetAsync("/responses/resp_1", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveRawTargetPlusInIdEncodesAsPercent2BUpstream(CancellationToken ct)
    {
        Uri? captured = null;
        var upstream = new HostCatalogHandler(request =>
        {
            captured = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"resp_a+b","object":"response","status":"completed","output":[]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });
        var dispatcher = new UpstreamDispatcher(
            new HostCatalogFactory(upstream),
            CopilotHeaders.FallbackEditorVersion,
            timeProvider: new FakeTimeProvider(QueueFixtureClock.Start));
        var handler = new ResponsesResourcesHandler(
            HostRuntimeFixture.Accessor(new ResponsesResourceBearerSource(), dispatcher: dispatcher));
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature
        {
            Protocol = "HTTP/1.1",
            Scheme = "http",
            Method = "GET",
            Path = "/responses/resp_a+b",
            PathBase = string.Empty,
            QueryString = string.Empty,
            RawTarget = "/responses/resp_a+b",
        });
        context.Request.Method = "GET";
        context.Request.Path = "/responses/resp_a+b";
        context.Response.Body = new MemoryStream();
        context.RequestAborted = ct;

        await handler.HandleRetrieveAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(captured).IsNotNull();
        await Assert.That(captured!.PathAndQuery).IsEqualTo("/responses/resp_a%2Bb");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetCoversRoutesAndDeltaIds(CancellationToken ct)
    {
        string directory = FixtureDirectory();
        List<string> names = ResourceCaseNames().ToList();
        await Assert.That(names.Count).IsGreaterThanOrEqualTo(30);
        var seenDeltaIds = new HashSet<string>(StringComparer.Ordinal);
        var seenMethods = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            using JsonDocument request = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, name + ".request.json"), ct));
            using JsonDocument expected = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, name + ".expected.json"), ct));
            seenMethods.Add(request.RootElement.GetProperty("method").GetString()!);
            foreach (string suffix in FixtureSuffixes)
            {
                await Assert.That(File.Exists(Path.Combine(directory, name + suffix))).IsTrue().Because(name + suffix);
            }

            foreach (JsonElement delta in expected.RootElement.GetProperty("deltas").EnumerateArray())
            {
                string id = delta.GetProperty("id").GetString()!;
                await Assert.That(DeltaIds.ResponsesResources.Contains(id)).IsTrue().Because($"{name}: {id}");
                seenDeltaIds.Add(id);
            }

            foreach (JsonElement delta in expected.RootElement.GetProperty("upstreamDeltas").EnumerateArray())
            {
                string id = delta.GetProperty("id").GetString()!;
                await Assert.That(DeltaIds.ResponsesResources.Contains(id)).IsTrue().Because($"{name}: {id}");
                seenDeltaIds.Add(id);
            }
        }

        await Assert.That(seenMethods.SetEquals(KnownMethods)).IsTrue();
        await Assert.That(seenDeltaIds.Contains("legacy-upgrade")).IsTrue();
        await Assert.That(seenDeltaIds.Contains("deprecated-dropped")).IsTrue();
        await Assert.That(seenDeltaIds.Contains("runtime-error-message")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string SnapshotJson(JsonElement expected)
    {
        var headers = new JsonObject();
        foreach ((string name, string value) in ReadStringMap(expected, "headers"))
        {
            headers[name] = value;
        }

        var snapshot = new JsonObject
        {
            ["status"] = expected.GetProperty("status").GetInt32(),
            ["contentType"] = expected.GetProperty("contentType").GetString(),
            ["headers"] = headers,
            ["body"] = expected.GetProperty("body").GetString(),
        };
        return snapshot.ToJsonString();
    }

    private static JsonNode ApplyPatch(JsonNode node, JsonElement patch)
    {
        foreach (JsonElement operation in patch.EnumerateArray())
        {
            string op = operation.GetProperty("op").GetString()!;
            string path = operation.GetProperty("path").GetString()!;
            string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(static segment => segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal))
                .ToArray();
            if (segments.Length == 0)
            {
                if (op == "replace")
                {
                    return JsonNode.Parse(operation.GetProperty("value").GetRawText())!;
                }

                continue;
            }

            JsonNode parent = node;
            for (int index = 0; index < segments.Length - 1; index++)
            {
                parent = parent[segments[index]]!;
            }

            string key = segments[^1];
            if (op == "remove")
            {
                if (parent is JsonObject obj)
                {
                    obj.Remove(key);
                }
                else
                {
                    ((JsonArray)parent).RemoveAt(int.Parse(key));
                }
            }
            else
            {
                JsonNode value = JsonNode.Parse(operation.GetProperty("value").GetRawText())!;
                if (parent is JsonObject obj)
                {
                    obj[key] = value;
                }
                else
                {
                    ((JsonArray)parent)[int.Parse(key)] = value;
                }
            }
        }

        return node;
    }

    private static string BlankErrorMessage(string body)
    {
        JsonNode node = JsonNode.Parse(body)!;
        if (node["error"] is JsonObject error)
        {
            error["message"] = string.Empty;
        }

        return CanonicalNode(node);
    }

    private static string ActualErrorMessage(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("error", out JsonElement error)
            && error.TryGetProperty("message", out JsonElement message)
            ? message.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string CanonicalNode(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject obj => "{" + string.Join(",", obj.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => "\"" + pair.Key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\":" + CanonicalNode(pair.Value))) + "}",
        JsonArray array => "[" + string.Join(",", array.Select(CanonicalNode)) + "]",
        _ => node.ToJsonString(),
    };

    private static string Canonical(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return CanonicalNode(JsonNode.Parse(document.RootElement.GetRawText()));
    }

    private static bool CanonicalEqual(string left, string right) =>
        string.Equals(Canonical(left), Canonical(right), StringComparison.Ordinal);

    private static Dictionary<string, string> ReadStringMap(JsonElement parent, string name)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (parent.TryGetProperty(name, out JsonElement map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in map.EnumerateObject())
            {
                result[property.Name] = property.Value.GetString() ?? string.Empty;
            }
        }

        return result;
    }

    private static List<string> ReadDeltaIds(JsonElement expected)
    {
        var ids = new List<string>();
        foreach (JsonElement delta in expected.GetProperty("deltas").EnumerateArray())
        {
            ids.Add(delta.GetProperty("id").GetString()!);
        }

        return ids;
    }

    private static string? ReadHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return string.Join(",", values);
        }

        if (response.Content.Headers.TryGetValues(name, out values))
        {
            return string.Join(",", values);
        }

        return null;
    }

    private sealed record CapturedUpstream(
        string Method,
        string PathAndQuery,
        Dictionary<string, string> Headers,
        string? Body,
        string OriginalUrl);

    private sealed class ResponsesResourceBearerSource : IUpstreamBearerSource
    {
        public string? CurrentToken => "test-token";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(
                new Uri("https://copilot.api.test/"),
                "test-token",
                QueueFixtureClock.Start.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
