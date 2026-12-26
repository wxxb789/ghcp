using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

/// <summary>
/// The Responses structured-output cell: `output_config.format` becomes `text.format`
/// (`anthropic-to-responses.ts:340-360`), and a format the native Messages endpoint cannot serve
/// selects this cell instead of the Chat fallback.
/// </summary>
public sealed class ResponsesStructuredOutputTests
{
    private const string ResponsesOnlyCatalog =
        """[{"id":"responses-only","vendor":"OpenAI","name":"Responses Only","supported_endpoints":["/responses"],"capabilities":{"supports":{"structured_outputs":true}}}]""";

    private const string ChatOnlyCatalog =
        """[{"id":"chat-only","vendor":"OpenAI","name":"Chat Only","supported_endpoints":["/chat/completions"]}]""";

    private static string MessagesBody(string model, string outputConfig) =>
        $$"""
        {"model":"{{model}}","max_tokens":16,"messages":[{"role":"user","content":"hi"}],"output_config":{{outputConfig}}}
        """;

    private static async Task<(ModelProfile, AnthropicMessagesRequestFacts)> FactsAsync(
        string model, string catalogJson, string outputConfig, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(MessagesBody(model, outputConfig));
        AnthropicMessagesValidationResult validation =
            AnthropicMessagesRequestValidator.Validate(body, "application/json", acceptToolReference: false);
        await Assert.That(validation.Error).IsNull().Because($"{model}: {validation.Error?.Message} / {validation.Error?.Param}");
        return (await ProfileAsync(model, catalogJson, ct), validation.Facts!);
    }

    private static async Task<string> EncodedTextAsync(
        string model, string catalogJson, string outputConfig, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(MessagesBody(model, outputConfig));
        AnthropicMessagesValidationResult validation =
            AnthropicMessagesRequestValidator.Validate(body, "application/json", acceptToolReference: false);
        await Assert.That(validation.Error).IsNull().Because($"{model}: {validation.Error?.Message} / {validation.Error?.Param}");
        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelProfile profile = await ProfileAsync(model, catalogJson, ct);

        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                lease,
                facts,
                facts.Model,
                CopilotRequestContext.Read(new HeaderDictionary()));
            CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, profile);
            using JsonDocument document = JsonDocument.Parse(encoded.Body);
            return document.RootElement.TryGetProperty("text", out JsonElement text) ? text.GetRawText() : "absent";
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static async Task<ModelProfile> ProfileAsync(string model, string catalogJson, CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("{\"data\":" + catalogJson + "}", Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalog.InitializeAsync(ct);
        ModelResolutionResult resolution = new ModelResolver(CodecRuntimeFixture.Accessor(catalog))
            .Resolve(model, ModelResolutionScope.Messages);
        return new ModelProfile(resolution.Model, resolution.Reason);
    }

    [Test, Timeout(10_000)]
    public async Task JsonSchemaFormatMapsToTextFormat(CancellationToken ct)
    {
        string text = await EncodedTextAsync(
            "responses-only",
            ResponsesOnlyCatalog,
            """{"format":{"type":"json_schema","name":"out","schema":{"type":"object","properties":{"a":{"type":"string"}}}}}""",
            ct);
        await Assert.That(FixtureJson.CanonicalEqual(
                text,
                """{"format":{"type":"json_schema","name":"out","schema":{"type":"object","properties":{"a":{"type":"string"}}}}}"""))
            .IsTrue()
            .Because(text);
    }

    [Test, Timeout(10_000)]
    public async Task MissingNameDefaultsToAnthropicOutput(CancellationToken ct)
    {
        string text = await EncodedTextAsync(
            "responses-only",
            ResponsesOnlyCatalog,
            """{"format":{"type":"json_schema","schema":{"type":"object"}}}""",
            ct);
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement format = document.RootElement.GetProperty("format");
        await Assert.That(format.GetProperty("name").GetString()).IsEqualTo("anthropic_output");
        await Assert.That(format.TryGetProperty("description", out _)).IsFalse();
        await Assert.That(format.TryGetProperty("strict", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DescriptionAndStrictAreCarriedOnlyWhenSent(CancellationToken ct)
    {
        string withBoth = await EncodedTextAsync(
            "responses-only",
            ResponsesOnlyCatalog,
            """{"format":{"type":"json_schema","name":"out","schema":{"type":"object"},"description":"why","strict":false}}""",
            ct);
        using (JsonDocument document = JsonDocument.Parse(withBoth))
        {
            JsonElement format = document.RootElement.GetProperty("format");
            await Assert.That(format.GetProperty("description").GetString()).IsEqualTo("why");
            await Assert.That(format.GetProperty("strict").GetBoolean()).IsFalse();
        }

        string withStrict = await EncodedTextAsync(
            "responses-only",
            ResponsesOnlyCatalog,
            """{"format":{"type":"json_schema","schema":{"type":"object"},"strict":true}}""",
            ct);
        using (JsonDocument document = JsonDocument.Parse(withStrict))
        {
            JsonElement format = document.RootElement.GetProperty("format");
            await Assert.That(format.GetProperty("strict").GetBoolean()).IsTrue();
            await Assert.That(format.TryGetProperty("description", out _)).IsFalse();
        }
    }

    [Test, Timeout(10_000)]
    public async Task FormatTheNativeEndpointCannotServeSelectsTheResponsesCell(CancellationToken ct)
    {
        (ModelProfile profile, AnthropicMessagesRequestFacts facts) = await FactsAsync(
            "responses-only",
            ResponsesOnlyCatalog,
            """{"format":{"type":"json_schema","schema":{"type":"object"},"description":"why"}}""",
            ct);
        WireSelection selection = WireSelector.Select(ClientProtocol.AnthropicMessages, facts.GenericFacts, profile);
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(selection.Decision).IsEqualTo(new PassthroughDecision(PassthroughTier.Translated, ClientProtocol.AnthropicMessages, UpstreamWire.CopilotResponses));
    }

    [Test, Timeout(10_000)]
    public async Task ChatFallbackRejectsTheFormatWithThePinnedError(CancellationToken ct)
    {
        (ModelProfile profile, AnthropicMessagesRequestFacts facts) = await FactsAsync(
            "chat-only",
            ChatOnlyCatalog,
            """{"format":{"type":"json_schema","schema":{"type":"object"},"description":"why"}}""",
            ct);
        WireSelection selection = WireSelector.Select(ClientProtocol.AnthropicMessages, facts.GenericFacts, profile);
        await Assert.That(selection.Decision).IsEqualTo(new PassthroughDecision(PassthroughTier.Translated, ClientProtocol.AnthropicMessages, UpstreamWire.CopilotChat));
        await Assert.That(selection.Rejection).IsNotNull();
        await Assert.That(selection.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(selection.Rejection.Message).IsEqualTo(SemanticFieldList.OutputFormatError.Message);
    }
}
