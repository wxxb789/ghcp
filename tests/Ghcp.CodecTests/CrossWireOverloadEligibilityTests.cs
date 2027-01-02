using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadEligibilityTests
{
    private static readonly JsonElement Fixture = ReadFixture();

    private static JsonElement ReadFixture()
    {
        string path = Path.Combine(
            FixtureJson.FixtureDirectory("GenerativePipeline"),
            "CrossWireFallback",
            "eligibility-cases.json");
        using JsonDocument document = FixtureJson.ReadDocument(path);
        return document.RootElement.Clone();
    }

    private static string? Rejection(JsonElement entry)
    {
        JsonElement target = Fixture.GetProperty("targets").GetProperty(entry.GetProperty("target").GetString()!);
        var profile = new ModelProfile(target.Deserialize(CopilotModelsJsonContext.Default.CopilotModel)!);
        JsonElement optionElement = entry.GetProperty("options");
        var options = new WireSelectionOptions(
            ResponsesChatCompletionsFallback: optionElement.TryGetProperty("responsesChatCompletionsFallback", out JsonElement chat)
                && chat.GetBoolean(),
            DisableCrossWireReach: optionElement.TryGetProperty("disableCrossWireReach", out JsonElement reach)
                && reach.GetBoolean());
        byte[] body = Encoding.UTF8.GetBytes(entry.GetProperty("request").GetRawText());
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true);
        using JsonProbeDocument probe = JsonProbeDocument.Probe(body);
        string protocol = entry.GetProperty("protocol").GetString()!;
        return protocol switch
        {
            "messages" => OverloadFallbackEligibility.Rejection(
                AnthropicMessagesRequestFacts.Create(body, probe.Root, probe.HadBom),
                profile,
                options),
            "responses" => OverloadFallbackEligibility.Rejection(
                OpenAiResponsesRequestScanner.Scan(
                    body,
                    parsed.Root!,
                    parsed.HadBom,
                    inputTokensMode: false,
                    useFunctionApplyPatch: true),
                profile,
                options),
            _ => throw new InvalidOperationException($"Unknown fixture protocol: {protocol}"),
        };
    }

    private static async Task AssertCasesAsync(string testName, CancellationToken ct)
    {
        int count = 0;
        foreach (JsonElement entry in Fixture.GetProperty("cases").EnumerateArray())
        {
            if (entry.GetProperty("test").GetString() != testName)
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            count++;
            string? expected = entry.GetProperty("expected").GetString();
            string? actual = Rejection(entry);
            await Assert.That(actual).IsEqualTo(expected).Because(entry.GetProperty("name").GetString() ?? testName);
        }

        await Assert.That(count).IsGreaterThan(0).Because(testName);
    }

    [Test, Timeout(10_000)]
    public Task MessagesChatOnlyTargetEligible(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesChatOnlyTargetEligible), ct);

    [Test, Timeout(10_000)]
    public Task MessagesUnroutableTargetEligible(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesUnroutableTargetEligible), ct);

    [Test, Timeout(10_000)]
    public Task MessagesResponsesOnlyTargetEligible(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesResponsesOnlyTargetEligible), ct);

    [Test, Timeout(10_000)]
    public Task MessagesFormatOnChatTargetRejected(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesFormatOnChatTargetRejected), ct);

    [Test, Timeout(10_000)]
    public Task MessagesFormatOnResponsesTargetEligible(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesFormatOnResponsesTargetEligible), ct);

    [Test, Timeout(10_000)]
    public Task MessagesImageOnlyTargetRejected(CancellationToken ct) =>
        AssertCasesAsync(nameof(MessagesImageOnlyTargetRejected), ct);

    [Test, Timeout(10_000)]
    public Task ResponsesMessagesOnlyTargetEligibleWithReachOn(CancellationToken ct) =>
        AssertCasesAsync(nameof(ResponsesMessagesOnlyTargetEligibleWithReachOn), ct);

    [Test, Timeout(10_000)]
    public Task ResponsesMessagesOnlyTargetRejectedWithReachOff(CancellationToken ct) =>
        AssertCasesAsync(nameof(ResponsesMessagesOnlyTargetRejectedWithReachOff), ct);

    [Test, Timeout(10_000)]
    public Task ResponsesChatBridgeJsonObjectExemptWithoutStructuredOutputs(CancellationToken ct) =>
        AssertCasesAsync(nameof(ResponsesChatBridgeJsonObjectExemptWithoutStructuredOutputs), ct);

    [Test, Timeout(10_000)]
    public Task ResponsesMessagesJsonObjectRequiresStructuredOutputs(CancellationToken ct) =>
        AssertCasesAsync(nameof(ResponsesMessagesJsonObjectRequiresStructuredOutputs), ct);
}
