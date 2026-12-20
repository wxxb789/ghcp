using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatResponseTests
{
    public static IEnumerable<string> NonStreamCases() => AnthropicToChatResponseFixture.Names(stream: false);

    [Test, MethodDataSource(nameof(NonStreamCases)), Timeout(10_000)]
    public async Task NonStreamMatchesPinnedResponse(string name, CancellationToken ct)
    {
        using JsonDocument metadataDocument = AnthropicToChatResponseFixture.ReadMetadata(name);
        JsonElement metadata = metadataDocument.RootElement;
        byte[] upstream = AnthropicToChatResponseFixture.ReadUpstream(name, metadata);
        var output = new ArrayBufferWriter<byte>();
        var effects = new List<string>();
        int status;
        try
        {
            ConversationResponse response = CopilotChatResponseDecoder.Decode(upstream, effects);
            AnthropicMessagesResponseEncoder.Write(output, response);
            status = 200;
        }
        catch (ProxyErrorException exception)
        {
            ProxyError error = exception.Error;
            status = error.HttpStatus;
            using var writer = new Utf8JsonWriter(output);
            ProxyErrorBody.WriteAnthropic(writer, error, ProxyErrorBody.TypeFor(error));
        }

        using JsonDocument expectedDocument = JsonDocument.Parse(AnthropicToChatResponseFixture.ReadExpected(name, sse: false));
        using JsonDocument actualDocument = JsonDocument.Parse(output.WrittenMemory);
        JsonElement expected = expectedDocument.RootElement;
        JsonElement actual = actualDocument.RootElement;
        await Assert.That(status).IsEqualTo(metadata.GetProperty("expectedStatus").GetInt32());
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected)).IsTrue().Because(
            $"{name}: expected {expected.GetRawText()}; actual {actual.GetRawText()}");

        if (expected.TryGetProperty("content", out JsonElement expectedParts))
        {
            JsonElement actualParts = actual.GetProperty("content");
            for (int index = 0; index < expectedParts.GetArrayLength(); index++)
            {
                if (expectedParts[index].TryGetProperty("input", out JsonElement expectedInput))
                {
                    // JSON equality alone misses JS index-key ordering and number spelling.
                    await Assert.That(actualParts[index].GetProperty("input").GetRawText()).IsEqualTo(expectedInput.GetRawText());
                }
            }
        }

        await AnthropicToChatResponseFixture.AssertEffectsAsync(metadata, effects);
    }
}
