using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorSelectionTests
{
    private static CopilotModel Model(string id, params string[] endpoints) =>
        new()
        {
            Id = JsonElement.Parse("\"" + id + "\""),
            SupportedEndpoints = [.. endpoints],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports(),
                Limits = new CopilotModelLimits(),
            },
        };

    private static (GhcpConfigFile File, List<string> Warnings) ReadConfig(string text)
    {
        var warnings = new List<string>();
        GhcpConfigFile file = new ConfigFileReader(new PlainFileStore()).ReadDecodedText(text, warnings.Add);
        return (file, warnings);
    }

    [Test, Timeout(10_000)]
    public async Task EmulatorOnNativeResponsesModelSelectsTranslatedTier(CancellationToken ct)
    {
        CopilotModel model = Model("gpt-4.1", "/chat/completions", "/responses");
        WireSelection selection = WireSelector.Select(
            ClientProtocol.OpenAiResponses,
            new RequestFacts(),
            new ModelProfile(model),
            new WireSelectionOptions(ResponsesEmulator: true));
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(selection.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotResponses);
        await Assert.That(selection.Decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiResponses);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmulatorOffKeepsPassthroughPatched(CancellationToken ct)
    {
        CopilotModel model = Model("gpt-4.1", "/chat/completions", "/responses");
        WireSelection explicitOff = WireSelector.Select(
            ClientProtocol.OpenAiResponses,
            new RequestFacts(),
            new ModelProfile(model),
            new WireSelectionOptions(ResponsesEmulator: false));
        WireSelection defaultSelect = WireSelector.Select(
            ClientProtocol.OpenAiResponses,
            new RequestFacts(),
            new ModelProfile(model));
        foreach (WireSelection selection in new[] { explicitOff, defaultSelect })
        {
            await Assert.That(selection.Rejection).IsNull();
            await Assert.That(selection.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
            await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotResponses);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DefaultOptionsKeepEmulatorOff(CancellationToken ct)
    {
        await Assert.That(default(WireSelectionOptions).ResponsesEmulator).IsFalse();
        await Assert.That(new WireSelectionOptions().ResponsesEmulator).IsFalse();
        await Assert.That(new WireSelectionOptions(ResponsesChatCompletionsFallback: true).ResponsesEmulator).IsFalse();
        await Assert.That(new WireSelectionOptions(DisableCrossWireReach: true).ResponsesEmulator).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmulatorOnUnresolvedModelStillRejected(CancellationToken ct)
    {
        WireSelection selection = WireSelector.Select(
            ClientProtocol.OpenAiResponses,
            new RequestFacts(),
            new ModelProfile(null),
            new WireSelectionOptions(ResponsesEmulator: true));
        await Assert.That(selection.Rejection).IsNotNull();
        await Assert.That(selection.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(selection.Rejection.Param).IsEqualTo("model");
        await Assert.That(selection.Rejection.Message).IsEqualTo("The selected model could not be resolved.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmulatorOnBridgeAndMessagesSelectionsUnchanged(CancellationToken ct)
    {
        CopilotModel chatOnly = Model("claude-sonnet-5", "/chat/completions");
        CopilotModel messagesOnly = Model("claude-sonnet-4.5", "/v1/messages");
        foreach (bool emulator in new[] { true, false })
        {
            WireSelection bridge = WireSelector.Select(
                ClientProtocol.OpenAiResponses,
                new RequestFacts(),
                new ModelProfile(chatOnly),
                new WireSelectionOptions(ResponsesChatCompletionsFallback: true, ResponsesEmulator: emulator));
            await Assert.That(bridge.Rejection).IsNull();
            await Assert.That(bridge.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
            await Assert.That(bridge.Decision.Tier).IsEqualTo(PassthroughTier.Translated);

            WireSelection messages = WireSelector.Select(
                ClientProtocol.OpenAiResponses,
                new RequestFacts(),
                new ModelProfile(messagesOnly),
                new WireSelectionOptions(DisableCrossWireReach: false, ResponsesEmulator: emulator));
            await Assert.That(messages.Rejection).IsNull();
            await Assert.That(messages.Decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
            await Assert.That(messages.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigDefaultsAreOffAndFourHourTtl(CancellationToken ct)
    {
        (GhcpConfigFile absent, List<string> absentWarnings) = ReadConfig(string.Empty);
        await Assert.That(absent.EffectiveResponsesOfficialEmulator).IsFalse();
        await Assert.That(absent.EffectiveResponsesOfficialEmulatorTtlSeconds).IsEqualTo(14400);
        await Assert.That(absentWarnings.Count).IsEqualTo(0);

        (GhcpConfigFile explicitConfig, List<string> explicitWarnings) = ReadConfig(
            """{"responsesOfficialEmulator":true,"responsesOfficialEmulatorTtlSeconds":5}""");
        await Assert.That(explicitConfig.EffectiveResponsesOfficialEmulator).IsTrue();
        await Assert.That(explicitConfig.EffectiveResponsesOfficialEmulatorTtlSeconds).IsEqualTo(5);
        await Assert.That(explicitWarnings.Count).IsEqualTo(0);

        (GhcpConfigFile invalid, List<string> invalidWarnings) = ReadConfig(
            """{"responsesOfficialEmulator":"yes","responsesOfficialEmulatorTtlSeconds":0}""");
        await Assert.That(invalid.EffectiveResponsesOfficialEmulator).IsFalse();
        await Assert.That(invalid.EffectiveResponsesOfficialEmulatorTtlSeconds).IsEqualTo(14400);
        await Assert.That(invalidWarnings.Count).IsGreaterThan(0);
        await Assert.That(invalidWarnings.Any(static warning =>
            warning.Contains("responsesOfficialEmulator:", StringComparison.Ordinal))).IsTrue();
        await Assert.That(invalidWarnings.Any(static warning =>
            warning.Contains("responsesOfficialEmulatorTtlSeconds:", StringComparison.Ordinal))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RegistryKeysAreAppliedWithOwner0015AndNotPending(CancellationToken ct)
    {
        GhcpConfigKey? emulator = GhcpConfigKeyRegistry.Find("responsesOfficialEmulator");
        GhcpConfigKey? ttl = GhcpConfigKeyRegistry.Find("responsesOfficialEmulatorTtlSeconds");
        await Assert.That(emulator).IsNotNull();
        await Assert.That(ttl).IsNotNull();
        await Assert.That(emulator!.OwnerGoal).IsEqualTo("0015");
        await Assert.That(ttl!.OwnerGoal).IsEqualTo("0015");
        await Assert.That(emulator.AppliedInThisBuild).IsTrue();
        await Assert.That(ttl.AppliedInThisBuild).IsTrue();

        (GhcpConfigFile file, List<string> warnings) = ReadConfig(
            """{"responsesOfficialEmulator":true,"responsesOfficialEmulatorTtlSeconds":60,"m365":{"endpoint":"https://delve.office.com/api"}}""");
        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);
        IReadOnlyList<string> derived =
        [
            .. GhcpConfigKeyRegistry.Keys
                .Where(key => !key.AppliedInThisBuild
                    && file.PresentKeys.Contains(key.Name, StringComparer.Ordinal))
                .Select(key => $"{key.Name} ({key.OwnerGoal})"),
        ];
        await Assert.That(pending.SequenceEqual(derived)).IsTrue();
        await Assert.That(pending.Any(static item =>
            item.StartsWith("responsesOfficialEmulator", StringComparison.Ordinal))).IsFalse();
        bool m365Pending = pending.Any(static item => item.StartsWith("m365 ", StringComparison.Ordinal));
        bool m365Applied = GhcpConfigKeyRegistry.Find("m365")!.AppliedInThisBuild;
        await Assert.That(m365Pending).IsEqualTo(!m365Applied);
        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RuntimeOptionsDefaultsMatchContract(CancellationToken ct)
    {
        var defaults = new GhcpRuntimeOptions
        {
            GitHubToken = "token",
            GitHubApiBaseUrl = new Uri("https://api.test/"),
        };
        await Assert.That(defaults.ResponsesOfficialEmulator).IsFalse();
        await Assert.That(defaults.ResponsesOfficialEmulatorTtlSeconds).IsEqualTo(14400);

        var explicitOptions = new GhcpRuntimeOptions
        {
            GitHubToken = "token",
            GitHubApiBaseUrl = new Uri("https://api.test/"),
            ResponsesOfficialEmulator = true,
            ResponsesOfficialEmulatorTtlSeconds = 600,
        };
        await Assert.That(explicitOptions.ResponsesOfficialEmulator).IsTrue();
        await Assert.That(explicitOptions.ResponsesOfficialEmulatorTtlSeconds).IsEqualTo(600);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
