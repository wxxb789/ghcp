using System.Buffers;
using System.Text;

namespace Ghcp.CodecTests;

public sealed class CrossWireUsageTests
{
    private static readonly string[] Cases =
    [
        "chat-to-responses-nonstream",
        "chat-to-responses-stream",
        "chat-to-messages-nonstream",
        "chat-to-messages-stream",
        "responses-to-chat-nonstream",
        "responses-to-chat-stream",
        "responses-to-messages-nonstream",
        "responses-to-messages-stream",
    ];

    public static IEnumerable<string> CaseNames() => Cases;

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task UsageCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("Usage");
        string basePath = Path.Combine(directory, caseName);
        switch (caseName)
        {
            case "chat-to-responses-nonstream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.json", ct);
                    (byte[]? body, var error, _) = await CrossWireFixture.RunChatToResponsesResponseAsync(
                        upstream,
                        CrossWireFixture.Parse("""{"includeUsage":false}"""),
                        ct);
                    await Assert.That(error).IsNull().Because(caseName + ": " + error?.Message);
                    await AssertJsonAsync(caseName, body!, basePath + ".expected.chat.json", ct);
                    break;
                }

            case "chat-to-responses-stream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
                    (byte[] output, var error, _) = await CrossWireFixture.RunChatToResponsesStreamAsync(
                        upstream,
                        CrossWireFixture.Parse("""{"includeUsage":true}"""),
                        ct);
                    await Assert.That(error).IsNull().Because(caseName + ": " + error?.Message);
                    await CrossWireFixture.AssertSameStreamAsync(caseName, Encoding.UTF8.GetString(output), basePath + ".expected.chat.sse", ct);
                    break;
                }

            case "chat-to-messages-nonstream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.json", ct);
                    (byte[]? body, var error, _) = await CrossWireFixture.RunChatToMessagesResponseAsync(
                        upstream,
                        CrossWireFixture.Parse("""{"includeUsage":false}"""),
                        ct);
                    await Assert.That(error).IsNull().Because(caseName + ": " + error?.Message);
                    await AssertJsonAsync(caseName, body!, basePath + ".expected.chat.json", ct);
                    break;
                }

            case "chat-to-messages-stream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
                    (byte[] output, var error, _) = await CrossWireFixture.RunChatToMessagesStreamAsync(
                        upstream,
                        CrossWireFixture.Parse("""{"includeUsage":true}"""),
                        ct);
                    await Assert.That(error).IsNull().Because(caseName + ": " + error?.Message);
                    await CrossWireFixture.AssertSameStreamAsync(caseName, Encoding.UTF8.GetString(output), basePath + ".expected.chat.sse", ct);
                    break;
                }

            case "responses-to-chat-nonstream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.json", ct);
                    var effects = new List<string>();
                    Ghcp.Kernel.Conversation.ConversationResponse response =
                        Ghcp.Features.CopilotChatWire.CopilotChatBridgeDecoder.Decode(
                            upstream,
                            effects.Add,
                            2_000_000,
                            "bridge-model");
                    var context = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesBridgeContext
                    {
                        RequestModel = "bridge-model",
                    };
                    byte[] body = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesAdapter()
                        .EncodeResponse(response, context);
                    await AssertJsonAsync(caseName, body, basePath + ".expected.responses.json", ct);
                    break;
                }

            case "responses-to-chat-stream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
                    var effects = new List<string>();
                    var context = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesBridgeContext
                    {
                        RequestModel = "bridge-model",
                    };
                    var output = new ArrayBufferWriter<byte>(1024);
                    using (var encoder = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesAdapter()
                        .CreateStreamEncoder(output, context))
                    {
                        Ghcp.Features.CopilotChatWire.CopilotChatBridgeDecoder.DecodeSse(
                            upstream,
                            encoder.Write,
                            effects.Add,
                            context.OutputCharLimit,
                            context.RequestModel);
                    }

                    await CrossWireFixture.AssertSameStreamAsync(
                        caseName,
                        Encoding.UTF8.GetString(output.WrittenSpan),
                        basePath + ".expected.responses.sse",
                        ct);
                    break;
                }

            case "responses-to-messages-nonstream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.json", ct);
                    var effects = new List<string>();
                    Ghcp.Kernel.Conversation.ConversationResponse response =
                        Ghcp.Features.CopilotMessagesWire.CopilotMessagesResponseDecoder.Decode(upstream, effects);
                    var context = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesBridgeContext
                    {
                        RequestModel = "messages-model",
                    };
                    byte[] body = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesAdapter()
                        .EncodeResponse(response, context);
                    await AssertJsonAsync(caseName, body, basePath + ".expected.responses.json", ct);
                    break;
                }

            case "responses-to-messages-stream":
                {
                    byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
                    var effects = new List<string>();
                    var context = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesBridgeContext
                    {
                        RequestModel = "messages-model",
                    };
                    var output = new ArrayBufferWriter<byte>(1024);
                    using (var encoder = new Ghcp.Features.OpenAiResponsesProtocol.OpenAiResponsesAdapter()
                        .CreateStreamEncoder(output, context))
                    {
                        _ = await Ghcp.Features.CopilotMessagesWire.CopilotMessagesSseDecoder.DecodeAsync(
                            _ => Task.FromResult<Stream>(new MemoryStream(upstream)),
                            encoder.Write,
                            _ => ValueTask.FromResult(new System.IO.Pipelines.FlushResult(false, false)),
                            CancellationToken.None);
                    }

                    await CrossWireFixture.AssertSameStreamAsync(
                        caseName,
                        Encoding.UTF8.GetString(output.WrittenSpan),
                        basePath + ".expected.responses.sse",
                        ct);
                    break;
                }

            default:
                throw new InvalidOperationException("Unknown usage case: " + caseName);
        }

        _ = ct;
    }

    private static async Task AssertJsonAsync(string caseName, byte[] actualBytes, string expectedPath, CancellationToken ct)
    {
        string actual = CrossWireFixture.Normalize(Encoding.UTF8.GetString(actualBytes));
        string expected = CrossWireFixture.Normalize(await File.ReadAllTextAsync(expectedPath, ct));
        bool equal = FixtureJson.CanonicalEqual(CrossWireFixture.Parse(actual), CrossWireFixture.Parse(expected));
        await Assert.That(equal).IsTrue().Because($"{caseName}: actual {actual} expected {expected}");
    }
}
