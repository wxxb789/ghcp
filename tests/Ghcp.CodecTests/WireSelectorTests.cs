using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class WireSelectorTests
{
    private static JsonDocument ReadOracle(string protocol) =>
        FixtureJson.ReadDocument(Path.Combine(FixtureJson.FixtureDirectory("WireSelection"), protocol + ".oracle.json"));

    public static IEnumerable<(string Protocol, int Index, string Name)> OracleRows()
    {
        foreach (string protocol in new[] { "messages", "chat" })
        {
            using JsonDocument oracle = ReadOracle(protocol);
            for (int index = 0; index < oracle.RootElement.GetArrayLength(); index++)
            {
                yield return (protocol, index, oracle.RootElement[index].GetProperty("name").GetString()!);
            }
        }
    }

    [Test, MethodDataSource(nameof(OracleRows)), Timeout(10_000)]
    public async Task SelectionMatchesPinnedReference(string protocol, int index, string name, CancellationToken ct)
    {
        using JsonDocument oracle = ReadOracle(protocol);
        JsonElement row = oracle.RootElement[index];
        JsonElement input = row.GetProperty("input");
        byte[] body = Encoding.UTF8.GetBytes(input.GetRawText());
        bool isMessages = protocol == "messages";
        ClientProtocol client = isMessages ? ClientProtocol.AnthropicMessages : ClientProtocol.OpenAiChat;
        RequestFacts facts = isMessages
            ? AnthropicMessagesRequestValidator.Validate(body, "application/json").Facts!.GenericFacts
            : OpenAiChatRequestValidator.Validate(body, "application/json").Facts!.GenericFacts;
        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(row.GetProperty("catalog"), default, ct);
        ModelResolutionResult resolved = resolver.Resolve(input.GetProperty("model").GetString()!,
            isMessages ? ModelResolutionScope.Messages : ModelResolutionScope.Chat);
        WireSelection selection = WireSelector.Select(client, facts, new ModelProfile(resolved.Model, resolved.Reason));
        string? oraclePath = row.GetProperty("ghcProxyPath").GetString();
        string? oracleModel = row.GetProperty("ghcProxyModel").GetString();
        JsonElement expected = row.GetProperty("oracleBody");
        foreach (JsonElement delta in row.GetProperty("deltas").EnumerateArray())
        {
            switch (delta.GetProperty("id").GetString())
            {
                case "messages-family-native":
                    oraclePath = "/v1/messages";
                    break;
                case "messages-responses-pending":
                    expected = delta.GetProperty("patch")[0].GetProperty("value");
                    break;
            }
        }

        await Assert.That(selection.Rejection?.HttpStatus ?? 200).IsEqualTo(row.GetProperty("expectedStatus").GetInt32()).Because(name);
        if (selection.Rejection is { } rejection)
        {
            using JsonDocument error = JsonDocument.Parse(AnthropicErrorEncoder.Encode(rejection));
            await Assert.That(JsonElement.DeepEquals(error.RootElement, expected)).IsTrue();
        }

        if (oraclePath is not null)
        {
            UpstreamWire wire = oraclePath switch
            {
                "/v1/messages" => UpstreamWire.CopilotMessages,
                "/responses" => UpstreamWire.CopilotResponses,
                "/chat/completions" => UpstreamWire.CopilotChat,
                _ => throw new InvalidDataException($"Unexpected oracle path {oraclePath}"),
            };
            await Assert.That(selection.Decision.Wire).IsEqualTo(wire).Because(name);
            await Assert.That(selection.Decision.Tier).IsEqualTo(
                !isMessages || wire == UpstreamWire.CopilotMessages ? PassthroughTier.PassthroughPatched : PassthroughTier.Translated)
                .Because(name);
            await Assert.That(selection.Decision.ClientProtocol).IsEqualTo(client).Because(name);
            await Assert.That(resolved.ResolvedModel).IsEqualTo(oracleModel).Because(name);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ForwardRawKeepsChatProtocolAndCopilotChatWire(CancellationToken ct)
    {
        var decision = new PassthroughDecision(PassthroughTier.ForwardRaw, ClientProtocol.OpenAiChat, UpstreamWire.CopilotChat);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiChat);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatClientAndWireWithKnownModelIsPatched(CancellationToken ct)
    {
        var model = new CopilotModel { SupportedEndpoints = ["/chat/completions"] };
        WireSelection decision = WireSelector.Select(
            ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(model));

        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelStillUsesPassthroughPatched(CancellationToken ct)
    {
        WireSelection decision = WireSelector.Select(
            ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(null));

        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Decision.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyModelIsRejectedBeforeWireSelection(CancellationToken ct)
    {
        var profile = new ModelProfile(new CopilotModel { SupportedEndpoints = ["/v1/images/generations"] });
        foreach (ClientProtocol protocol in new[] { ClientProtocol.OpenAiChat, ClientProtocol.AnthropicMessages })
        {
            WireSelection result = WireSelector.Select(protocol, new RequestFacts(), profile);
            await Assert.That(result.Rejection?.HttpStatus).IsEqualTo(400);
            await Assert.That(result.Rejection?.Param).IsEqualTo("model");
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamAndNonStreamBothStayPatchedForChat(CancellationToken ct)
    {
        WireSelection stream = WireSelector.Select(
            ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(null));
        WireSelection nonStream = WireSelector.Select(
            ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(null));

        await Assert.That(stream.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(nonStream.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonChatClientOnCopilotChatIsTranslated(CancellationToken ct)
    {
        WireSelection decision = WireSelector.Select(
            ClientProtocol.AnthropicMessages, new RequestFacts(), new ModelProfile(null));

        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Decision.ClientProtocol).IsEqualTo(ClientProtocol.AnthropicMessages);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire(CancellationToken ct)
    {
        WireSelection result = WireSelector.Select(ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(MessagesModel()));
        await Assert.That(result.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(result.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(result.Rejection).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownChatModelDefaultsToCopilotChat(CancellationToken ct)
    {
        WireSelection decision = WireSelector.Select(
            ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(null));

        await Assert.That(decision.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static CopilotModel MessagesModel(
        string[]? endpoints = null,
        bool structuredOutputs = true,
        bool adaptiveThinking = false) =>
        new()
        {
            Id = JsonElement.Parse("\"claude-opus-5.5\""),
            SupportedEndpoints = endpoints?.ToList() ?? ["/v1/messages"],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports
                {
                    StructuredOutputs = structuredOutputs,
                    AdaptiveThinking = adaptiveThinking,
                },
            },
        };

    private static WireSelection DecideMessages(RequestFacts facts, CopilotModel? model) =>
        WireSelector.Select(ClientProtocol.AnthropicMessages, facts, new ModelProfile(model));

    [Test, Timeout(10_000)]
    public async Task NativeModelWithoutFormatIsPatched(CancellationToken ct)
    {
        WireSelection decision = DecideMessages(new RequestFacts(), MessagesModel());
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatOnlyModelIsTranslated(CancellationToken ct)
    {
        WireSelection result = DecideMessages(new RequestFacts(), MessagesModel(["/chat/completions"]));
        await Assert.That(result.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(result.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(result.Rejection).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelWithoutFormatIsTranslated(CancellationToken ct)
    {
        WireSelection result = DecideMessages(new RequestFacts(), null);
        await Assert.That(result.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(result.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(result.Rejection).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task NativeEligibleModelWithFormatIsPatched(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        WireSelection decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatWithoutStructuredOutputsIsRejectedFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        WireSelection decision = DecideMessages(facts, MessagesModel(structuredOutputs: false));
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(decision.Rejection.Message).IsEqualTo("Anthropic output_config.format requires a model whose native Messages endpoint accepts output_config, or Responses endpoint support.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StrictFormatIsRejectedFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts
        {
            OutputConfigFormat = OutputConfigFormatState.Present,
            OutputConfigFormatStrict = true,
        };
        WireSelection decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DescriptionFormatIsRejectedFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts
        {
            OutputConfigFormat = OutputConfigFormatState.Present,
            OutputConfigFormatDescription = true,
        };
        WireSelection decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullFormatIsTreatedAsAbsent(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Null };
        WireSelection decision = DecideMessages(facts, MessagesModel(structuredOutputs: false));
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatOnResponsesOnlyModelIsRejectedPending(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        WireSelection decision = DecideMessages(facts, MessagesModel(["/responses"], structuredOutputs: false));
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelWithFormatGetsFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        WireSelection decision = DecideMessages(facts, model: null);
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelWithResponsesEndpointIsPendingEvenWithFormat(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        WireSelection decision = DecideMessages(facts, MessagesModel(["/v1/messages", "/responses"], structuredOutputs: false));
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(decision.Rejection.Message).IsEqualTo("Messages for this model are not supported until the Responses path exists (Goal 0009).");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NativeCandidateTakesPrecedenceOverChatAndResponses(CancellationToken ct)
    {
        WireSelection decision = WireSelector.Select(
            ClientProtocol.AnthropicMessages, new RequestFacts(), new ModelProfile(MessagesModel(["/chat/completions", "/responses", "/v1/messages"])));
        await Assert.That(decision.Decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(decision.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CatalogModelWithoutEndpointsIsTranslated(CancellationToken ct)
    {
        WireSelection result = DecideMessages(new RequestFacts(), new CopilotModel());
        await Assert.That(result.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(result.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(result.Rejection).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task ForwardRawNeverChosenForGenerativeClients(CancellationToken ct)
    {
        WireSelection chat = WireSelector.Select(ClientProtocol.OpenAiChat, new RequestFacts(), new ModelProfile(null));
        WireSelection messages = DecideMessages(new RequestFacts(), null);
        await Assert.That(chat.Decision.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(messages.Decision.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
    [Test, Arguments("/chat/completions", ModelResolutionReason.Family, UpstreamWire.CopilotChat, false),
     Arguments("/responses", ModelResolutionReason.Family, UpstreamWire.CopilotChat, false),
     Arguments("/responses", ModelResolutionReason.Normalized, UpstreamWire.CopilotResponses, true),
     Arguments("/responses", ModelResolutionReason.Exact, UpstreamWire.CopilotResponses, true),
     Timeout(10_000)]
    public async Task ResponsesEligibilityDependsOnTheResolution(string endpoint, ModelResolutionReason reason, UpstreamWire wire, bool rejected, CancellationToken ct)
    {
        var profile = new ModelProfile(MessagesModel(["/chat/completions", endpoint]), reason);
        WireSelection result = WireSelector.Select(ClientProtocol.AnthropicMessages, new RequestFacts(), profile);
        await Assert.That(result.Decision.Wire).IsEqualTo(wire);
        await Assert.That(result.Rejection is not null).IsEqualTo(rejected);
    }
}
