using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Sse;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

internal static class ResponsesParitySupport
{
    internal const string BasicRequest = """{"model":"gpt-4.1","input":"hi"}""";

    internal static async Task<HttpResponseMessage> PostResponsesAsync(
        HttpClient client,
        string path,
        string body,
        string? contentType = "application/json",
        (string Name, string Value)[]? headers = null)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (contentType is not null)
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        foreach ((string name, string value) in headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    internal static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        byte[] body = await response.Content.ReadAsByteArrayAsync(ct);
        return JsonDocument.Parse(body);
    }

    internal static Func<HttpMessageHandler, HttpMessageHandler> RespondResponses(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler,
        Action? onCall = null)
    {
        return inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, cancellationToken) =>
            {
                string path = message.RequestUri?.AbsolutePath ?? string.Empty;
                if (!path.StartsWith("/responses", StringComparison.Ordinal))
                {
                    return await invoker.SendAsync(message, cancellationToken);
                }

                onCall?.Invoke();
                return await handler(message, cancellationToken);
            });
        };
    }

    internal static HttpResponseMessage JsonResponse(
        int status,
        string body,
        string contentType = "application/json",
        (string Name, string Value)[]? headers = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        response.Content = new StringContent(body, Encoding.UTF8, contentType);
        foreach ((string name, string value) in headers ?? [])
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    internal static async Task<ResponsesCaptureEntry> LastResponsesCaptureAsync(string directory, CancellationToken ct)
    {
        List<ResponsesCaptureEntry> entries = ReadCapture(directory);
        await Task.CompletedTask;
        await Assert.That(ct.IsCancellationRequested).IsFalse();
        return entries.Last(entry => entry.Path == MockEndpointMap.ResponsesPath);
    }

    internal sealed record ParsedSseEvent(string? Id, string? Event, string Data);

    internal sealed record ParsedSse(bool Complete, string? Trailing, List<ParsedSseEvent> Events);

    internal static ParsedSse ParseSse(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var events = new List<ParsedSseEvent>();
        using var reader = new SseFrameReader(SseFieldRule.FetchEventStream);
        var sequence = new ReadOnlySequence<byte>(bytes);
        var sequenceReader = new SequenceReader<byte>(sequence);
        while (reader.TryRead(ref sequenceReader, out SseFrame frame, isFinalBlock: true))
        {
            events.Add(new ParsedSseEvent(
                frame.Id,
                frame.Event,
                Encoding.UTF8.GetString(frame.Data.Span)));
        }

        string? trailing = sequenceReader.End
            ? null
            : Encoding.UTF8.GetString(sequence.Slice(sequenceReader.Position).ToArray());
        return new ParsedSse(sequenceReader.End && !reader.HasPendingFrame, trailing, events);
    }

    internal static bool SseEventsEqual(string actualText, string expectedText)
    {
        ParsedSse actual = ParseSse(actualText);
        ParsedSse expected = ParseSse(expectedText);
        return actual.Complete
            && expected.Complete
            && actual.Events.Count == expected.Events.Count
            && actual.Events.SequenceEqual(expected.Events);
    }

    internal static async Task AssertSseEventsEqualAsync(string actualText, string expectedText, CancellationToken ct)
    {
        ParsedSse actual = ParseSse(actualText);
        ParsedSse expected = ParseSse(expectedText);
        await Assert.That(actual.Complete).IsTrue().Because($"unterminated trailing SSE bytes: {actual.Trailing}");
        await Assert.That(expected.Complete).IsTrue().Because($"unterminated trailing SSE bytes: {expected.Trailing}");
        await Assert.That(actual.Events.Count).IsEqualTo(expected.Events.Count).Because($"actual={actualText} expected={expectedText}");
        for (int index = 0; index < expected.Events.Count; index++)
        {
            await Assert.That(actual.Events[index]).IsEqualTo(expected.Events[index]).Because($"event {index}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    internal static List<ResponsesCaptureEntry> ReadCapture(string captureDirectory)
    {
        var entries = new List<ResponsesCaptureEntry>();
        foreach (string file in Directory.GetFiles(captureDirectory, "*.jsonl"))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonElement header in root.GetProperty(MockCaptureWriter.HeadersKey).EnumerateArray())
                {
                    headers.Add(header.GetString()!);
                }

                var headerValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty(MockCaptureWriter.HeaderValuesKey, out JsonElement values))
                {
                    foreach (JsonProperty property in values.EnumerateObject())
                    {
                        headerValues[property.Name] = property.Value.GetString()!;
                    }
                }

                entries.Add(new ResponsesCaptureEntry(
                    root.GetProperty(MockCaptureWriter.PathKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.BodyKey).GetString()!,
                    headers,
                    headerValues));
            }
        }

        return entries;
    }

    internal static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    internal static bool CanonicalEqual(string leftJson, string rightJson)
    {
        using JsonDocument left = JsonDocument.Parse(leftJson);
        using JsonDocument right = JsonDocument.Parse(rightJson);
        return CanonicalEqual(left.RootElement, right.RootElement);
    }

    internal static bool CanonicalEqual(JsonElement left, JsonElement right)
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

    internal sealed record ResponsesCaptureEntry(
        string Path,
        string Body,
        HashSet<string> Headers,
        Dictionary<string, string> HeaderValues);
}
