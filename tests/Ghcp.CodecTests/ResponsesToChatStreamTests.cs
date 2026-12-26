using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ResponsesToChatStreamTests
{
    public static IEnumerable<string> CaseNames() =>
        ResponsesChatBridgeFixture.Names("stream", "*.upstream.sse");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task StreamCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = ResponsesChatBridgeFixture.DirectoryPath("stream");
        string basePath = Path.Combine(directory, caseName);
        using JsonDocument meta = FixtureJson.ReadDocument(basePath + ".meta.json");
        JsonElement root = meta.RootElement;
        JsonElement requestElement = root.GetProperty("request");
        byte[] requestBody = Encoding.UTF8.GetBytes(requestElement.GetRawText());
        OpenAiResponsesValidationResult validation = ResponsesChatBridgeFixture.Validate(requestBody, true);
        await Assert.That(validation.Error).IsNull().Because($"{caseName}: request validation");
        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResponsesChatBridgeFixture.ResolveAsync(
            root,
            facts.Model,
            ModelResolutionScope.Responses,
            ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        using RequestBufferLease lease = await ResponsesChatBridgeFixture.LeaseAsync(requestBody, ct);
        ResponsesChatBridgeEncoded encoded = ResponsesChatBridgeRequest.Encode(
            lease,
            facts,
            profile,
            resolution,
            new CopilotRequestContext(),
            useFunctionApplyPatch: true);

        byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
        var effects = new List<string>();
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var encoder = new OpenAiResponsesStreamEncoder(buffer, encoded.Context))
        {
            CopilotChatBridgeDecoder.DecodeSse(
                upstream,
                encoder.Write,
                effects.Add,
                encoded.Context.OutputCharLimit,
                encoded.Context.RequestModel);
        }

        string actualText = ResponsesToChatResponseTests.Normalize(Encoding.UTF8.GetString(buffer.WrittenSpan));
        string expectedText = ResponsesToChatResponseTests.Normalize(
            await File.ReadAllTextAsync(basePath + ".client.sse", ct));
        List<(string Event, string Data)> actualEvents = MessagesToResponsesFixture.Events(Encoding.UTF8.GetBytes(actualText));
        List<(string Event, string Data)> expectedEvents = MessagesToResponsesFixture.Events(Encoding.UTF8.GetBytes(expectedText));
        await AssertSameJsonEvents(caseName, expectedEvents, actualEvents);

        var expectedEffects = new List<string>();
        if (root.TryGetProperty("effects", out JsonElement effectsElement))
        {
            expectedEffects = effectsElement.EnumerateArray().Select(static item => item.GetString()!).ToList();
        }

        await Assert.That(string.Join("\n", effects.Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join("\n", expectedEffects.Order(StringComparer.Ordinal)))
            .Because($"{caseName}: effects");
    }

    private static async Task AssertSameJsonEvents(
        string caseName,
        List<(string Event, string Data)> expected,
        List<(string Event, string Data)> actual)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.Count).Because(caseName);
        for (int index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index].Event).IsEqualTo(expected[index].Event)
                .Because($"{caseName}: event {index}");
            bool equal = FixtureJson.CanonicalEqual(
                JsonElement.Parse(actual[index].Data),
                JsonElement.Parse(expected[index].Data));
            await Assert.That(equal).IsTrue()
                .Because($"{caseName}: event {index} {expected[index].Event}\nactual {actual[index].Data}\nexpected {expected[index].Data}");
        }
    }
}
