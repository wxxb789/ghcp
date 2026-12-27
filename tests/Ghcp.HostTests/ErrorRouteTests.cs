using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.CodecTests;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ErrorRouteTests
{
    private static readonly FrozenSet<string> RetriesZero = new[]
    {
        "chat-upstream-429-structured",
        "messages-upstream-429-nonstructured",
        "messages-upstream-429-structured",
        "messages-upstream-529-typed",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IEnumerable<string> CaseNames()
    {
        string directory = Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ErrorDialect");
        foreach (string file in Directory.GetFiles(directory, "*.request.json").Order(StringComparer.Ordinal))
        {
            yield return Path.GetFileName(file)[..^".request.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RouteErrorFixtureMatchesExpected(string caseName, CancellationToken ct)
    {
        string directory = Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ErrorDialect");
        using JsonDocument requestDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".request.json"), ct));
        using JsonDocument upstreamDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".upstream.json"), ct));
        using JsonDocument oracleDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct));
        using JsonDocument expectedDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".expected.json"), ct));
        JsonElement request = requestDoc.RootElement;
        JsonElement upstream = upstreamDoc.RootElement;
        JsonElement oracle = oracleDoc.RootElement;
        JsonElement expected = expectedDoc.RootElement;
        bool regenerated = expected.TryGetProperty("upstreamCalls", out JsonElement expectedCalls);
        QueueFixtureClock timing = QueueFixtureClock.Open(directory, caseName, regenerated, RetriesZero.Contains(caseName));

        var upstreamState = new UpstreamState(
            upstream.GetProperty("mode").GetString()!,
            upstream.TryGetProperty("status", out JsonElement statusProp) ? statusProp.GetInt32() : 0,
            upstream.TryGetProperty("contentType", out JsonElement contentProp) ? contentProp.GetString() : null,
            ReadStringMap(upstream, "headers"),
            upstream.TryGetProperty("body", out JsonElement bodyProp) ? bodyProp.GetString() : null);
        int upstreamCalls = 0;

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
                    bool generative = path is "/v1/messages" or "/chat/completions" or "/v1/chat/completions" or "/chat/completions/";
                    if (!generative)
                    {
                        return await invoker.SendAsync(message, cancellationToken);
                    }

                    Interlocked.Increment(ref upstreamCalls);
                    switch (upstreamState.Mode)
                    {
                        case "timeout":
                            throw new TaskCanceledException("fixture timeout");
                        case "refused":
                            throw new HttpRequestException("Connection refused (fixture)");
                        case "response":
                            {
                                var response = new HttpResponseMessage((HttpStatusCode)upstreamState.Status);
                                byte[] bytes = Encoding.UTF8.GetBytes(upstreamState.Body ?? string.Empty);
                                response.Content = new ByteArrayContent(bytes);
                                if (upstreamState.ContentType is not null)
                                {
                                    response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upstreamState.ContentType);
                                }

                                foreach ((string name, string value) in upstreamState.Headers)
                                {
                                    response.Headers.TryAddWithoutValidation(name, value);
                                }

                                return response;
                            }

                        default:
                            throw new InvalidOperationException($"fixture {caseName} made an unexpected upstream call");
                    }
                });
            });

        string method = request.GetProperty("method").GetString()!;
        string requestPath = request.GetProperty("path").GetString()!;
        Dictionary<string, string> requestHeaders = ReadStringMap(request, "headers");
        string? requestBody = request.TryGetProperty("body", out JsonElement requestBodyProp) && requestBodyProp.ValueKind == JsonValueKind.String
            ? requestBodyProp.GetString()
            : null;

        using var message = new HttpRequestMessage(new HttpMethod(method), requestPath);
        if (requestBody is not null)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(requestBody));
            string contentType = requestHeaders.TryGetValue("content-type", out string? value) ? value : "application/json";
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
        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus).Because(caseName + ": " + actualText);
        if (regenerated || expectedStatus is 429 or 529)
        {
            await Assert.That(upstreamCalls).IsEqualTo(regenerated ? expectedCalls.GetInt32() : 1).Because($"{caseName}: upstream calls");
        }

        string? expectedContentType = expected.TryGetProperty("contentType", out JsonElement expectedContentTypeProperty)
            ? expectedContentTypeProperty.GetString()
            : null;
        if (expectedContentType is not null)
        {
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo(expectedContentType).Because(caseName);
        }

        foreach ((string name, string value) in ReadStringMap(expected, "headers"))
        {
            string? actualHeader = ReadHeader(response, name);
            if (string.Equals(name, "x-request-id", StringComparison.OrdinalIgnoreCase))
            {
                string? caller = requestHeaders.FirstOrDefault(
                    pair => string.Equals(pair.Key, "x-request-id", StringComparison.OrdinalIgnoreCase)).Value;
                await AssertCorrelationHeader(actualHeader, caller, value, caseName);
                continue;
            }

            await Assert.That(actualHeader).IsEqualTo(value).Because($"{caseName}: header {name}");
        }

        string expectedText = expected.GetProperty("body").GetString()!;
        if (regenerated)
        {
            await Assert.That(actualText).IsEqualTo(expectedText).Because(caseName);
            await Assert.That(actualText).IsEqualTo(oracle.GetProperty("body").GetString()).Because(caseName);
            await Assert.That(expectedStatus).IsEqualTo(oracle.GetProperty("status").GetInt32()).Because(caseName);
            await Assert.That(upstreamCalls).IsEqualTo(oracle.GetProperty("upstreamCalls").GetInt32()).Because(caseName);
            await Assert.That(ReadHeader(response, "retry-after")).IsEqualTo(ReadStringMap(oracle, "headers")["retry-after"]).Because(caseName);
            return;
        }

        List<string> deltaIds = ReadDeltaIds(expected);
        bool runtimeMessage = deltaIds.Contains("runtime-error-message");
        bool noChoices = deltaIds.Contains("chat-response-no-choices") || deltaIds.Contains("messages-chat-no-choices");
        if (expectedText.Length == 0)
        {
            await Assert.That(actualText).IsEqualTo(string.Empty).Because(caseName);
            await Assert.That(oracle.GetProperty("body").GetString()).IsEqualTo(string.Empty).Because(caseName);
            await Assert.That(oracle.GetProperty("status").GetInt32()).IsEqualTo(expectedStatus).Because(caseName);
        }
        else if (noChoices)
        {
            using JsonDocument actualDoc = JsonDocument.Parse(actualText);
            JsonElement error = actualDoc.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error").Because(caseName);
            await Assert.That(error.GetProperty("message").GetString()).IsNotEmpty().Because(caseName);
            await Assert.That(oracle.GetProperty("status").GetInt32()).IsNotEqualTo(expectedStatus).Because(caseName);
        }
        else if (runtimeMessage)
        {
            using JsonDocument actualDoc = JsonDocument.Parse(actualText);
            using JsonDocument expectedDocBody = JsonDocument.Parse(expectedText);
            using JsonDocument oracleDocBody = JsonDocument.Parse(oracle.GetProperty("body").GetString()!);
            await Assert.That(BlankErrorMessage(actualDoc.RootElement)).IsEqualTo(BlankErrorMessage(expectedDocBody.RootElement)).Because(caseName);
            await Assert.That(BlankErrorMessage(actualDoc.RootElement)).IsEqualTo(BlankErrorMessage(oracleDocBody.RootElement)).Because(caseName);
            await Assert.That(actualDoc.RootElement.GetProperty("error").GetProperty("message").GetString()).IsNotEmpty().Because(caseName);
            await Assert.That(oracleDocBody.RootElement.GetProperty("error").GetProperty("message").GetString()).IsNotEmpty().Because(caseName);
            await Assert.That(oracle.GetProperty("status").GetInt32()).IsEqualTo(expectedStatus).Because(caseName);
        }
        else
        {
            await Assert.That(CanonicalEqual(actualText, expectedText)).IsTrue()
                .Because($"{caseName}: actual {actualText} expected {expectedText}");
            await Assert.That(oracle.GetProperty("status").GetInt32()).IsEqualTo(expectedStatus).Because(caseName);
            await Assert.That(CanonicalEqual(oracle.GetProperty("body").GetString()!, expectedText)).IsTrue()
                .Because(caseName);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetCoversBothDialectsAndAllowedDeltas(CancellationToken ct)
    {
        string directory = Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ErrorDialect");
        List<string> names = CaseNames().ToList();
        await Assert.That(names.Count).IsGreaterThanOrEqualTo(12);
        int anthropic = 0;
        int openAi = 0;
        foreach (string name in names)
        {
            using JsonDocument request = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, name + ".request.json"), ct));
            using JsonDocument expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, name + ".expected.json"), ct));
            string path = request.RootElement.GetProperty("path").GetString()!;
            if (path.StartsWith("/v1/messages", StringComparison.Ordinal))
            {
                anthropic++;
            }
            else
            {
                openAi++;
            }

            foreach (string delta in ReadDeltaIds(expected.RootElement))
            {
                await Assert.That(DeltaIds.ErrorRoute.Contains(delta)).IsTrue().Because($"{name}: {delta}");
            }

            foreach (string suffix in new[] { ".upstream.json", ".oracle.json", ".expected.json" })
            {
                await Assert.That(File.Exists(Path.Combine(directory, name + suffix))).IsTrue().Because(name + suffix);
            }
        }

        await Assert.That(anthropic).IsGreaterThanOrEqualTo(6);
        await Assert.That(openAi).IsGreaterThanOrEqualTo(6);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed record UpstreamState(
        string Mode,
        int Status,
        string? ContentType,
        Dictionary<string, string> Headers,
        string? Body);

    private static Dictionary<string, string> ReadStringMap(JsonElement parent, string property)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parent.TryGetProperty(property, out JsonElement map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty item in map.EnumerateObject())
            {
                result[item.Name] = item.Value.GetString()!;
            }
        }

        return result;
    }

    private static async Task AssertCorrelationHeader(string? actual, string? caller, string upstreamValue, string caseName)
    {
        await Assert.That(actual).IsNotNull().Because($"{caseName}: x-request-id");
        if (!string.IsNullOrEmpty(caller))
        {
            await Assert.That(actual).IsEqualTo(caller).Because($"{caseName}: x-request-id caller");
        }
        else
        {
            await Assert.That(Guid.TryParse(actual, out _)).IsTrue().Because($"{caseName}: x-request-id uuid {actual}");
        }

        await Assert.That(actual).IsNotEqualTo(upstreamValue).Because($"{caseName}: upstream x-request-id leaked");
    }

    private static List<string> ReadDeltaIds(JsonElement expected)
    {
        var ids = new List<string>();
        if (expected.TryGetProperty("deltas", out JsonElement deltas) && deltas.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement delta in deltas.EnumerateArray())
            {
                ids.Add(delta.GetProperty("id").GetString()!);
            }
        }

        return ids;
    }

    private static string? ReadHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return string.Join(",", values);
        }

        if (response.Content.Headers.TryGetValues(name, out IEnumerable<string>? contentValues))
        {
            return string.Join(",", contentValues);
        }

        return null;
    }

    private static string BlankErrorMessage(JsonElement root)
    {
        JsonElement error = root.GetProperty("error");
        var dict = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (JsonProperty property in error.EnumerateObject())
        {
            dict[property.Name] = property.Name == "message" ? "<message>" : property.Value.GetRawText();
        }

        return (root.TryGetProperty("type", out JsonElement type) ? type.GetString() : "") + "|" + string.Join(";", dict.Select(pair => pair.Key + "=" + pair.Value));
    }

    private static bool CanonicalEqual(string leftJson, string rightJson)
    {
        using JsonDocument left = JsonDocument.Parse(leftJson);
        using JsonDocument right = JsonDocument.Parse(rightJson);
        return CanonicalEqual(left.RootElement, right.RootElement);
    }

    private static bool CanonicalEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        if (left.ValueKind == JsonValueKind.Object)
        {
            Dictionary<string, JsonElement> leftProperties = left.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            Dictionary<string, JsonElement> rightProperties = right.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            return leftProperties.Count == rightProperties.Count
                && leftProperties.All(pair => rightProperties.TryGetValue(pair.Key, out JsonElement other) && CanonicalEqual(pair.Value, other));
        }

        if (left.ValueKind == JsonValueKind.Array)
        {
            return left.GetArrayLength() == right.GetArrayLength()
                && left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => CanonicalEqual(pair.First, pair.Second));
        }

        if (left.ValueKind == JsonValueKind.Number)
        {
            return left.TryGetDouble(out double leftNumber) && right.TryGetDouble(out double rightNumber)
                && (leftNumber == rightNumber || leftNumber.Equals(rightNumber));
        }

        if (left.ValueKind == JsonValueKind.String)
        {
            return left.GetString() == right.GetString();
        }

        return true;
    }
}
