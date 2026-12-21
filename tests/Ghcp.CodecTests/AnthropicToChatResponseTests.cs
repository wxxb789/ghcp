using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatResponseTests
{
    public static IEnumerable<string> NonStreamCases() =>
        AnthropicToChatResponseFixture.Names(stream: false).Where(static name => name != AnthropicToChatResponseIdTests.Fixture);

    public static IEnumerable<string> AllCases() => AnthropicToChatResponseFixture.AllNames();

    [Test, MethodDataSource(nameof(AllCases)), Timeout(10_000)]
    public async Task OracleDeltasMatchClientExpectation(string name, CancellationToken ct)
    {
        using JsonDocument metadata = AnthropicToChatResponseFixture.ReadMetadata(name);
        await AnthropicToChatResponseFixture.AssertOracleDeltasMatchClientAsync(name, metadata.RootElement);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(NonStreamCases)), Timeout(10_000)]
    public Task NonStreamMatchesPinnedResponse(string name, CancellationToken ct) => AssertNonStreamAsync(name);

    internal static async Task AssertNonStreamAsync(string name)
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

        using JsonDocument expectedDocument = JsonDocument.Parse(AnthropicToChatResponseFixture.ReadExpected(name, metadata));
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

    [Test, Arguments("zero-choices"), Arguments("bad-tool-arguments"), Arguments("empty-tool-arguments"),
     Arguments("http-image"), Arguments("unsupported-image-media-type"), Timeout(10_000)]
    public async Task ResponseTranslationFailuresUseTranslationFailureKind(string name, CancellationToken ct)
    {
        using JsonDocument metadata = AnthropicToChatResponseFixture.ReadMetadata(name);
        byte[] upstream = AnthropicToChatResponseFixture.ReadUpstream(name, metadata.RootElement);
        ProxyErrorException? failure = null;
        try
        {
            _ = CopilotChatResponseDecoder.Decode(upstream, []);
        }
        catch (ProxyErrorException exception)
        {
            failure = exception;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(502);
        await Assert.That(failure.Error.Code).IsNull();
        await Assert.That(failure.Error.Param).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Arguments("""{"id":null,"model":null,"choices":[]}"""),
     Arguments("""{"choices":[],"id":17,"model":{"ignored":true}}"""), Timeout(10_000)]
    public async Task EmptyChoicesWithUnusedMetadataReturnsTranslationFailure(string body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ProxyErrorException? failure = null;
        try
        {
            _ = CopilotChatResponseDecoder.Decode(Encoding.UTF8.GetBytes(body), []);
        }
        catch (ProxyErrorException exception)
        {
            failure = exception;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(502);
        await Assert.That(failure.Error.Message).IsEqualTo("Upstream response contained no choices");
    }

    [Test, Timeout(10_000)]
    public async Task MissingResponseMetadataStillDefaultsToEmptyText(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ConversationResponse response = CopilotChatResponseDecoder.Decode(
            """{"choices":[{"index":0,"message":{"content":"hi"},"finish_reason":"stop"}]}"""u8.ToArray(), []);

        await Assert.That(response.Id.Decode()).IsEqualTo(string.Empty);
        await Assert.That(response.ServedModel.Decode()).IsEqualTo(string.Empty);
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8NonStreamResponseUsesReplacementCharacter(CancellationToken ct)
    {
        byte[] body =
        [
            .. Encoding.UTF8.GetBytes("""{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"bad"""),
            0xC3,
            0x28,
            .. Encoding.UTF8.GetBytes(""" "},"finish_reason":"stop"}]}"""),
        ];
        ConversationResponse response = CopilotChatResponseDecoder.Decode(body, []);
        var output = new ArrayBufferWriter<byte>();
        AnthropicMessagesResponseEncoder.Write(output, response);
        using JsonDocument client = JsonDocument.Parse(output.WrittenMemory);
        await Assert.That(client.RootElement.GetProperty("content")[0].GetProperty("text").GetString())
            .IsEqualTo("bad\uFFFD( ");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamResponseStripsOneLeadingUtf8Bom(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(
            """{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"hi"},"finish_reason":"stop"}]}""");
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. body];
        ConversationResponse response = CopilotChatResponseDecoder.Decode(withBom, []);

        await Assert.That(response.Id.Decode()).IsEqualTo("x");
        await Assert.That(response.ServedModel.Decode()).IsEqualTo("m");
        await Assert.That(response.StopReason).IsEqualTo(ConversationStopReason.EndTurn);
        await Assert.That(response.Output.Length).IsEqualTo(1);
        await Assert.That(((ConversationPart.TextPart)response.Output[0]).Text.Decode()).IsEqualTo("hi");

        byte[] withTwoBoms = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. body];
        ProxyErrorException? failure = null;
        try
        {
            _ = CopilotChatResponseDecoder.Decode(withTwoBoms, []);
        }
        catch (ProxyErrorException exception)
        {
            failure = exception;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.Error.HttpStatus).IsEqualTo(500);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UsageCacheReadPreservesMissingNullAndZero(CancellationToken ct)
    {
        string[] cases =
        [
            """{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"x"},"finish_reason":"stop"}],"usage":{"prompt_tokens":11,"completion_tokens":3}}""",
            """{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"x"},"finish_reason":"stop"}],"usage":{"prompt_tokens":11,"completion_tokens":3,"prompt_tokens_details":{}}}""",
            """{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"x"},"finish_reason":"stop"}],"usage":{"prompt_tokens":11,"completion_tokens":3,"prompt_tokens_details":{"cached_tokens":null}}}""",
            """{"id":"x","model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"x"},"finish_reason":"stop"}],"usage":{"prompt_tokens":11,"completion_tokens":3,"prompt_tokens_details":{"cached_tokens":0}}}""",
        ];
        foreach (string body in cases)
        {
            ConversationResponse response = CopilotChatResponseDecoder.Decode(Encoding.UTF8.GetBytes(body), []);
            var output = new ArrayBufferWriter<byte>();
            AnthropicMessagesResponseEncoder.Write(output, response);
            using JsonDocument client = JsonDocument.Parse(output.WrittenMemory);
            JsonElement usage = client.RootElement.GetProperty("usage");
            await Assert.That(usage.GetProperty("input_tokens").GetInt32()).IsEqualTo(11).Because(body);
            bool present = usage.TryGetProperty("cache_read_input_tokens", out JsonElement cached);
            bool expectedNull = body.Contains("\"cached_tokens\":null", StringComparison.Ordinal);
            bool expectedZero = body.Contains("\"cached_tokens\":0", StringComparison.Ordinal);
            await Assert.That(present).IsEqualTo(expectedNull || expectedZero).Because(body);
            if (expectedNull)
            {
                await Assert.That(cached.ValueKind).IsEqualTo(JsonValueKind.Null).Because(body);
            }
            else if (expectedZero)
            {
                await Assert.That(cached.GetInt32()).IsEqualTo(0).Because(body);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
