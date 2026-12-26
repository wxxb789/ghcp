using System.Text;
using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class BridgeSelectionConfigTests
{
    private const string Catalog = """
        [
          {"id":"cfg-chat","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}},
          {"id":"cfg-chat-messages","supported_endpoints":["/chat/completions","/v1/messages"],"capabilities":{"supports":{},"limits":{}}},
          {"id":"cfg-none","supported_endpoints":["/v1/images/generations"],"capabilities":{"supports":{},"limits":{}}},
          {"id":"cfg-responses","supported_endpoints":["/responses","/chat/completions"],"capabilities":{"supports":{},"limits":{}}}
        ]
        """;

    private static async Task<WireSelection> SelectAsync(
        string model,
        bool fallback,
        CancellationToken ct,
        bool defaultOverload = false)
    {
        byte[] body = Encoding.UTF8.GetBytes($$"""{"model":"{{model}}","store":false,"input":"hi"}""");
        OpenAiResponsesValidationResult validation =
            OpenAiResponsesRequestValidator.Validate(body, "application/json", true);
        await Assert.That(validation.Error).IsNull().Because(model);
        ModelResolver resolver = await ResponsesChatBridgeFixture.CatalogArrayAsync(Catalog, ct);
        ModelResolutionResult resolution = resolver.Resolve(model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        return defaultOverload
            ? WireSelector.Select(ClientProtocol.OpenAiResponses, validation.Facts!.GenericFacts, profile)
            : WireSelector.Select(
                ClientProtocol.OpenAiResponses,
                validation.Facts!.GenericFacts,
                profile,
                new WireSelectionOptions(fallback));
    }

    private static async Task<bool> EffectiveAsync(string? config, CancellationToken ct)
    {
        GhcpOptions options = await ResponsesChatBridgeFixture.OptionsAsync(config, ct);
        return options.File.EffectiveResponsesChatCompletionsFallback;
    }

    [Test, Timeout(10_000)]
    public async Task defaults(CancellationToken ct)
    {
        bool effective = await EffectiveAsync("{}", ct);
        await Assert.That(effective).IsFalse();
        WireSelection chat = await SelectAsync("cfg-chat", effective, ct);
        await Assert.That(chat.Rejection).IsNotNull();
        await Assert.That(chat.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(chat.Rejection.Message).IsEqualTo("The selected model does not support the responses endpoint.");
        await Assert.That(chat.Rejection.Param).IsEqualTo("model");
        WireSelection defaultOverload = await SelectAsync("cfg-chat", false, ct, defaultOverload: true);
        await Assert.That(defaultOverload.Rejection).IsNotNull();
        await Assert.That(defaultOverload.Rejection!.HttpStatus).IsEqualTo(400);
        WireSelection responses = await SelectAsync("cfg-responses", effective, ct);
        await Assert.That(responses.Rejection).IsNull();
        await Assert.That(responses.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(responses.Decision.Wire).IsEqualTo(UpstreamWire.CopilotResponses);
    }

    [Test, Timeout(10_000)]
    public async Task FallbackOnChatOnlyServed(CancellationToken ct)
    {
        bool effective = await EffectiveAsync("""{"responsesChatCompletionsFallback":true}""", ct);
        await Assert.That(effective).IsTrue();
        WireSelection selection = await SelectAsync("cfg-chat", effective, ct);
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(selection.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(selection.Decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiResponses);
    }

    [Test, Timeout(10_000)]
    public async Task FallbackOnChatAndMessagesServed(CancellationToken ct)
    {
        bool effective = await EffectiveAsync("""{"responsesChatCompletionsFallback":true}""", ct);
        WireSelection selection = await SelectAsync("cfg-chat-messages", effective, ct);
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(selection.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
    }

    [Test, Timeout(10_000)]
    public async Task FallbackOnNoSupportedEndpoint400(CancellationToken ct)
    {
        bool effective = await EffectiveAsync("""{"responsesChatCompletionsFallback":true}""", ct);
        WireSelection selection = await SelectAsync("cfg-none", effective, ct);
        await Assert.That(selection.Rejection).IsNotNull();
        await Assert.That(selection.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(selection.Rejection.Kind.ToString()).IsEqualTo("InvalidRequest");
    }

    [Test, Timeout(10_000)]
    public async Task FallbackOnResponsesCapablePassthrough(CancellationToken ct)
    {
        bool effective = await EffectiveAsync("""{"responsesChatCompletionsFallback":true}""", ct);
        WireSelection selection = await SelectAsync("cfg-responses", effective, ct);
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(selection.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotResponses);
    }
}
