using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class PassthroughDecisionTests
{
    [Test, Timeout(10_000)]
    public async Task ForwardRawKeepsChatProtocolAndCopilotChatWire(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.ForForwardRaw(
            ClientProtocol.OpenAiChat,
            UpstreamWire.CopilotChat);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiChat);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatClientAndWireWithKnownModelIsPatched(CancellationToken ct)
    {
        var model = new CopilotModel { SupportedEndpoints = ["/chat/completions"] };
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            new ModelResolutionResult("m", "m", model));

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelStillUsesPassthroughPatched(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyModelIsStillPatchedSoTheRunnerRejectsIt(CancellationToken ct)
    {
        var model = new CopilotModel { SupportedEndpoints = ["/v1/images/generations"] };
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            new ModelResolutionResult("img", "img", model));

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamAndNonStreamBothStayPatchedForChat(CancellationToken ct)
    {
        PassthroughDecision stream = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);
        PassthroughDecision nonStream = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(stream.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(nonStream.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonChatClientOnCopilotChatIsTranslated(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.AnthropicMessages);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonChatWireUsesTranslated(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotMessages],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyCandidatesDefaultToCopilotChat(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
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

    private static PassthroughDecision DecideMessages(RequestFacts facts, CopilotModel? model) =>
        PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotMessages],
            facts,
            model is null ? null : new ModelResolutionResult("claude-opus-5.5", "claude-opus-5.5", model));

    [Test, Timeout(10_000)]
    public async Task NativeModelWithoutFormatIsPatched(CancellationToken ct)
    {
        PassthroughDecision decision = DecideMessages(new RequestFacts(), MessagesModel());
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatOnlyModelIsRejectedPending(CancellationToken ct)
    {
        PassthroughDecision decision = DecideMessages(new RequestFacts(), MessagesModel(["/chat/completions"]));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(decision.Rejection.Message).IsEqualTo(PassthroughDecision.NonNativePendingMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelWithoutFormatIsRejectedPending(CancellationToken ct)
    {
        PassthroughDecision decision = DecideMessages(new RequestFacts(), model: null);
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NativeEligibleModelWithFormatIsPatched(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        PassthroughDecision decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatWithoutStructuredOutputsIsRejectedFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        PassthroughDecision decision = DecideMessages(facts, MessagesModel(structuredOutputs: false));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(decision.Rejection.Message).IsEqualTo(PassthroughDecision.FormatNotSupportedMessage);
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
        PassthroughDecision decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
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
        PassthroughDecision decision = DecideMessages(facts, MessagesModel());
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullFormatIsTreatedAsAbsent(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Null };
        PassthroughDecision decision = DecideMessages(facts, MessagesModel(structuredOutputs: false));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatOnResponsesOnlyModelIsRejectedPending(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        PassthroughDecision decision = DecideMessages(facts, MessagesModel(["/responses"], structuredOutputs: false));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelWithFormatGetsFormat400(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        PassthroughDecision decision = DecideMessages(facts, model: null);
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelWithResponsesEndpointIsPendingEvenWithFormat(CancellationToken ct)
    {
        var facts = new RequestFacts { OutputConfigFormat = OutputConfigFormatState.Present };
        PassthroughDecision decision = DecideMessages(facts, MessagesModel(["/v1/messages", "/responses"], structuredOutputs: false));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("model");
        await Assert.That(decision.Rejection.Message).IsEqualTo(PassthroughDecision.NonNativePendingMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyCandidatesForMessagesDefaultToCopilotMessages(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [],
            new RequestFacts(),
            new ModelResolutionResult("m", "m", MessagesModel()));
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesClientOnChatWireIsTranslatedWithoutRejection(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            new ModelResolutionResult("m", "m", MessagesModel()));
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.Rejection).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ForwardRawNeverChosenForGenerativeClients(CancellationToken ct)
    {
        PassthroughDecision chat = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotMessages],
            new RequestFacts(),
            profile: null);
        PassthroughDecision messages = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);
        await Assert.That(chat.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(messages.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
