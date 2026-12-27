using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class CrossWireSelectionConfigTests
{
    private static JsonElement Fixture()
    {
        string path = Path.Combine(CrossWireFixture.DirectoryPath("Selection"), "config-cases.json");
        return CrossWireFixture.Meta(path);
    }

    private static async Task<GhcpOptions> ResolveOptionsAsync(JsonElement root, string caseName, CancellationToken ct)
    {
        JsonElement config = root.GetProperty("cases").GetProperty(caseName).GetProperty("config");
        return await ResponsesChatBridgeFixture.OptionsAsync(config.GetRawText(), ct);
    }

    private static async Task AssertCheckAsync(
        JsonElement root,
        JsonElement check,
        WireSelectionOptions options,
        CancellationToken ct)
    {
        string client = check.GetProperty("client").GetString()!;
        string model = check.GetProperty("model").GetString()!;
        ClientProtocol protocol = client == "Chat" ? ClientProtocol.OpenAiChat : ClientProtocol.OpenAiResponses;
        ModelResolutionScope scope = client == "Chat" ? ModelResolutionScope.Chat : ModelResolutionScope.Responses;
        if (check.TryGetProperty("options", out JsonElement explicitOptions))
        {
            options = new WireSelectionOptions(
                explicitOptions.TryGetProperty("responsesChatCompletionsFallback", out JsonElement fallback)
                    && fallback.GetBoolean(),
                explicitOptions.TryGetProperty("disableCrossWireReach", out JsonElement disable)
                    && disable.GetBoolean());
        }

        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(root.GetProperty("catalog"), default, ct);
        ModelResolutionResult resolution = resolver.Resolve(model, scope);
        WireSelection selection = WireSelector.Select(
            protocol,
            new RequestFacts(),
            new ModelProfile(resolution.Model, resolution.Reason),
            options);
        JsonElement expected = check.GetProperty("expected");
        if (expected.TryGetProperty("status", out JsonElement status))
        {
            await Assert.That(selection.Rejection).IsNotNull().Because(caseName(client, model));
            await Assert.That(selection.Rejection!.HttpStatus).IsEqualTo(status.GetInt32()).Because(caseName(client, model));
            if (expected.TryGetProperty("param", out JsonElement param))
            {
                await Assert.That(selection.Rejection.Param).IsEqualTo(param.GetString()).Because(caseName(client, model));
            }

            if (expected.TryGetProperty("message", out JsonElement message))
            {
                await Assert.That(selection.Rejection.Message).IsEqualTo(message.GetString()).Because(caseName(client, model));
            }

            return;
        }

        await Assert.That(selection.Rejection).IsNull().Because(caseName(client, model));
        await Assert.That(selection.Decision.Wire.ToString()).IsEqualTo(expected.GetProperty("wire").GetString()).Because(caseName(client, model));
        await Assert.That(selection.Decision.Tier.ToString()).IsEqualTo(expected.GetProperty("tier").GetString()).Because(caseName(client, model));
    }

    private static string caseName(string client, string model) => $"{client}/{model}";

    [Test, Timeout(10_000)]
    public async Task DefaultsCrossWireOn(CancellationToken ct)
    {
        JsonElement root = Fixture();
        GhcpOptions options = await ResolveOptionsAsync(root, "DefaultsCrossWireOn", ct);
        await Assert.That(options.File.CrossWireReach).IsNull().Because("config {} keeps the key unset");
        await Assert.That(options.File.EffectiveCrossWireReach).IsTrue();
        var selectionOptions = new WireSelectionOptions(
            options.File.EffectiveResponsesChatCompletionsFallback,
            DisableCrossWireReach: !options.File.EffectiveCrossWireReach);
        foreach (JsonElement check in root.GetProperty("cases").GetProperty("DefaultsCrossWireOn").GetProperty("checks").EnumerateArray())
        {
            await AssertCheckAsync(root, check, selectionOptions, ct);
        }

        // default(T) and new WireSelectionOptions() mean reach on as well.
        JsonElement defaultsCheck = root.GetProperty("cases").GetProperty("DefaultsCrossWireOn").GetProperty("checks")[0];
        await AssertCheckAsync(root, defaultsCheck, default, ct);
        await AssertCheckAsync(root, defaultsCheck, new WireSelectionOptions(), ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CrossWireOffChatResponses(CancellationToken ct)
    {
        await AssertCaseAsync("CrossWireOffChatResponses", ct);
    }

    [Test, Timeout(10_000)]
    public async Task CrossWireOffChatMessages(CancellationToken ct)
    {
        await AssertCaseAsync("CrossWireOffChatMessages", ct);
    }

    [Test, Timeout(10_000)]
    public async Task CrossWireOffResponsesMessages(CancellationToken ct)
    {
        await AssertCaseAsync("CrossWireOffResponsesMessages", ct);
    }

    private static async Task AssertCaseAsync(string caseName, CancellationToken ct)
    {
        JsonElement root = Fixture();
        GhcpOptions options = await ResolveOptionsAsync(root, caseName, ct);
        var selectionOptions = new WireSelectionOptions(
            options.File.EffectiveResponsesChatCompletionsFallback,
            DisableCrossWireReach: !options.File.EffectiveCrossWireReach);
        foreach (JsonElement check in root.GetProperty("cases").GetProperty(caseName).GetProperty("checks").EnumerateArray())
        {
            await AssertCheckAsync(root, check, selectionOptions, ct);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FallbackPrecedenceChatMessagesModel(CancellationToken ct)
    {
        JsonElement root = Fixture();
        GhcpOptions options = await ResolveOptionsAsync(root, "FallbackPrecedenceChatMessagesModel", ct);
        var selectionOptions = new WireSelectionOptions(
            options.File.EffectiveResponsesChatCompletionsFallback,
            DisableCrossWireReach: !options.File.EffectiveCrossWireReach);
        foreach (JsonElement check in root.GetProperty("cases").GetProperty("FallbackPrecedenceChatMessagesModel").GetProperty("checks").EnumerateArray())
        {
            await AssertCheckAsync(root, check, selectionOptions, ct);
        }

        await Assert.That(options.File.EffectiveCrossWireReach).IsTrue();
    }
}
