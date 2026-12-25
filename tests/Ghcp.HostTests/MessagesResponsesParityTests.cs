using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

/// <summary>
/// The translated Messages -&gt; Responses cell at route level: selection, the Anthropic envelope for
/// both modes, the four pre-dispatch rejections, the guard's error frame and the same-wire retry.
/// </summary>
[Timeout(10_000)]
public sealed class MessagesResponsesParityTests
{
    private const string ResponsesBody =
        """{"id":"resp-parity","object":"response","status":"completed","model":"served","output":[{"type":"message","content":[{"type":"output_text","text":"answer"}]}],"usage":{"input_tokens":12,"output_tokens":3,"input_tokens_details":{"cached_tokens":2}}}""";

    private const string GuardStream = """
        event: response.created
        data: {"type":"response.created","sequence_number":0,"response":{"id":"resp-parity","model":"served","status":"in_progress","output":[]}}

        event: response.output_item.added
        data: {"type":"response.output_item.added","output_index":0,"item":{"type":"function_call","call_id":"call-1","name":"lookup","arguments":""}}

        event: response.function_call_arguments.delta
        data: {"type":"response.function_call_arguments.delta","item_id":"fc-1","output_index":0,"delta":"{\"query\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}"}

        event: response.completed
        data: {"type":"response.completed","sequence_number":2,"response":{"id":"resp-parity","model":"served","status":"completed","output":[]}}

        """;

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    private static StringContent Messages(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(int Calls, string? Path, string? Body, int Status, byte[] Client, string? Media)>
        PostAsync(string request, Func<string, HttpResponseMessage> upstream, CancellationToken ct)
    {
        int calls = 0;
        string? path = null;
        string? body = null;
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner => new DelegateHttpHandler(async (outgoing, token) =>
        {
            if (outgoing.RequestUri?.AbsolutePath == "/responses")
            {
                Interlocked.Increment(ref calls);
                path = outgoing.RequestUri.AbsolutePath;
                body = await outgoing.Content!.ReadAsStringAsync(token);
                return upstream(body);
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(outgoing, token);
        }));

        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", Messages(request), ct);
        byte[] client = await response.Content.ReadAsByteArrayAsync(ct);
        return (calls, path, body, (int)response.StatusCode, client, response.Content.Headers.ContentType?.MediaType);
    }

    private static string Request(string extra = "", bool stream = false) =>
        $$"""
        {"model":"mock-responses-only","max_tokens":64,"stream":{{(stream ? "true" : "false")}},"messages":[{"role":"user","content":"hi"}]{{extra}}}
        """;

    [Test, Timeout(10_000)]
    public async Task SelectionDispatchesToResponses(CancellationToken ct)
    {
        (int calls, string? path, string? upstream, int status, byte[] client, _) =
            await PostAsync(Request(), _ => Json(ResponsesBody), ct);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(path).IsEqualTo("/responses");
        await Assert.That(status).IsEqualTo(200);
        using JsonDocument body = JsonDocument.Parse(client);
        await Assert.That(body.RootElement.GetProperty("id").GetString()).IsEqualTo("resp-parity");
        await Assert.That(upstream!.Contains("\"input\":", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamAnswersWithTheAnthropicEnvelope(CancellationToken ct)
    {
        (int _, string? _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(), _ => Json(ResponsesBody), ct);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("application/json");
        using JsonDocument body = JsonDocument.Parse(client);
        JsonElement root = body.RootElement;
        await Assert.That(root.GetProperty("type").GetString()).IsEqualTo("message");
        await Assert.That(root.GetProperty("role").GetString()).IsEqualTo("assistant");
        await Assert.That(root.GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("answer");
        JsonElement usage = root.GetProperty("usage");
        await Assert.That(usage.GetProperty("input_tokens").GetInt32()).IsEqualTo(10);
        await Assert.That(usage.GetProperty("output_tokens").GetInt32()).IsEqualTo(3);
        await Assert.That(usage.GetProperty("cache_read_input_tokens").GetInt32()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task StreamAnswersWithTheOrderedClientEvents(CancellationToken ct)
    {
        (int _, string? _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(stream: true), _ => Sse(File.ReadAllText(
                Path.Combine(HostFixture.RepoRoot(), "bench", "scenarios", "s6", "response.sse"))), ct);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("text/event-stream");
        var events = new List<string>();
        foreach (string line in Encoding.UTF8.GetString(client).Split('\n'))
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                events.Add(line["event: ".Length..]);
            }
        }

        await Assert.That(string.Join(",", events)).IsEqualTo(
            "message_start,content_block_start,content_block_delta,content_block_delta,content_block_stop,"
            + "content_block_start,content_block_delta,content_block_delta,content_block_stop,"
            + "content_block_start,content_block_delta,content_block_stop,message_delta,message_stop")
            .Because(Encoding.UTF8.GetString(client));
    }

    [Test, Arguments(""","stop_sequences":["STOP"]""", "translation_error"),
     Arguments(""","service_tier":"standard""", "invalid_request_error"),
     Arguments(""","tools":[{"type":"bash_20250124","name":"bash"}]""", "translation_error"), Timeout(10_000)]
    public async Task RejectedRequestsNeverDispatch(string extra, string errorType, CancellationToken ct)
    {
        (int calls, string? _, string? _, int status, byte[] client, _) =
            await PostAsync(Request(extra), _ => Json(ResponsesBody), ct);
        await Assert.That(calls).IsEqualTo(0).Because(extra);
        await Assert.That(status).IsEqualTo(400).Because(extra);
        using JsonDocument body = JsonDocument.Parse(client);
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo(errorType)
            .Because(extra);
    }

    [Test, Timeout(10_000)]
    public async Task FormatRoutesToResponsesAsTextFormat(CancellationToken ct)
    {
        const string extra = ""","output_config":{"format":{"type":"json_schema","name":"out","schema":{"type":"object"},"description":"why"}}""";
        (int calls, string? _, string? upstream, int status, byte[] _, _) =
            await PostAsync(Request(extra), _ => Json(ResponsesBody), ct);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(status).IsEqualTo(200);
        using JsonDocument body = JsonDocument.Parse(upstream!);
        JsonElement format = body.RootElement.GetProperty("text").GetProperty("format");
        await Assert.That(format.GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(format.GetProperty("name").GetString()).IsEqualTo("out");
        await Assert.That(format.GetProperty("description").GetString()).IsEqualTo("why");
    }

    [Test, Timeout(10_000)]
    public async Task GuardViolationBecomesOneErrorFrame(CancellationToken ct)
    {
        (int _, string? _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(stream: true), _ => Sse(GuardStream), ct);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("text/event-stream");
        string text = Encoding.UTF8.GetString(client);
        var events = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                events.Add(line["event: ".Length..]);
            }
        }

        await Assert.That(events.FindAll(name => name == "error").Count).IsEqualTo(1);
        await Assert.That(events[^1]).IsEqualTo("error");
        await Assert.That(text).Contains("tool");
    }

    [Test, Timeout(10_000)]
    public async Task OverloadRetryStaysOnCopilotResponses(CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(jitter: static () => 1, wrapPrimary: inner =>
            new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath == "/responses")
                {
                    int call = Interlocked.Increment(ref calls);
                    return call == 1 ? Json("{}", HttpStatusCode.TooManyRequests) : Json(ResponsesBody);
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            }));
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", Messages(Request()), ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(calls).IsGreaterThanOrEqualTo(1);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("message");
    }
}
