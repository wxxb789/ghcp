using System.Text;
using Ghcp.Kernel.Wire;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CrossWireReachOffTests
{
    private static Task<TestApp> StartReachOffAsync(
        OverloadFallbackMap fallbackMap,
        Func<HttpMessageHandler, HttpMessageHandler> wrapPrimary) =>
        HostFixture.StartAsync(
            crossWireReach: false,
            overloadFallbacks: fallbackMap,
            upstreamQueueMaxRetries: 0,
            wrapPrimary: wrapPrimary);

    [Test, Timeout(10_000)]
    public async Task ChatOnResponsesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct)
    {
        await CrossWireParityTests.RunCaseAsync("ReachOff", "chat-responses-only", StartReachOffAsync, ct);
        await AssertChatPassthroughRejectsJsonSchemaAsync(ct);
    }

    private static async Task AssertChatPassthroughRejectsJsonSchemaAsync(CancellationToken ct)
    {
        var captured = new List<string>();
        await using TestApp app = await HostFixture.StartAsync(
            crossWireReach: false,
            upstreamQueueMaxRetries: 0,
            wrapPrimary: inner => new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath is string path
                    && path is "/responses" or "/v1/messages" or "/chat/completions")
                {
                    lock (captured)
                    {
                        captured.Add(path);
                    }
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            }));
        const string body =
            """{"model":"mock-responses-only","messages":[{"role":"user","content":"hello"}],"response_format":{"type":"json_schema","json_schema":{"name":"out","schema":{"type":"object"}}}}""";
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/chat/completions", content, ct);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400).Because("passthrough Chat json_schema");
        await Assert.That(actual).IsEqualTo(
            """{"error":{"message":"Invalid request payload","type":"invalid_request_error","param":"openai.chat","details":[{"path":["response_format","type"],"message":"Invalid input: expected \u0022json_object\u0022","code":"invalid_value"}]}}""");
        await Assert.That(captured.Count).IsEqualTo(0).Because("rejected before upstream dispatch");
    }

    [Test, Timeout(10_000)]
    public Task ChatOnMessagesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct) =>
        CrossWireParityTests.RunCaseAsync("ReachOff", "chat-messages-only", StartReachOffAsync, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesOnMessagesOnlyModelReturns400WithReachOff(CancellationToken ct) =>
        CrossWireParityTests.RunCaseAsync("ReachOff", "responses-messages-only", StartReachOffAsync, ct);
}
