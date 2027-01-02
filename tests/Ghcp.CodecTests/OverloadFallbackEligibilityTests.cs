using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class OverloadFallbackEligibilityTests
{
    private static readonly JsonElement Oracle = ReadOracle();

    public static IEnumerable<(string Protocol, int RequestIndex, string RequestName, string Target)> Cases()
    {
        foreach (JsonProperty protocol in Oracle.GetProperty("eligibility").EnumerateObject())
        {
            int index = 0;
            foreach (JsonElement request in protocol.Value.EnumerateArray())
            {
                foreach (JsonProperty result in request.GetProperty("results").EnumerateObject())
                {
                    yield return (protocol.Name, index, request.GetProperty("name").GetString()!, result.Name);
                }

                index++;
            }
        }
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task AdvertisedModelCapabilitiesGateRequestedFeatures(
        string protocol, int requestIndex, string requestName, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        JsonElement row = Oracle.GetProperty("eligibility").GetProperty(protocol)[requestIndex];
        JsonElement outcome = row.GetProperty("results").GetProperty(target);
        string? expected = outcome.GetProperty("reason").GetString();
        var profile = new ModelProfile(Oracle.GetProperty("targets").GetProperty(target)
            .Deserialize(CopilotModelsJsonContext.Default.CopilotModel)!);
        // Goal 0011c adds the reach-on Responses -> Messages cell; the oracle predates that delta.
        if (protocol == "responses"
            && expected == "unsupported-endpoint"
            && !ModelResolver.IsImageOnly(profile.Model)
            && profile.SupportsEndpoint("/v1/messages"))
        {
            JsonElement request = row.GetProperty("request");
            bool structured = request.TryGetProperty("text", out JsonElement text)
                && text.TryGetProperty("format", out JsonElement format)
                && format.TryGetProperty("type", out JsonElement type)
                && type.GetString() != "text";
            expected = structured && profile.Model?.Capabilities?.Supports?.StructuredOutputs != true
                ? "unsupported-structured-output"
                : null;
        }

        byte[] body = Encoding.UTF8.GetBytes(row.GetProperty("request").GetRawText());
        string? actual = Rejection(protocol, body, profile);
        await Assert.That(actual).IsEqualTo(expected).Because($"{protocol}/{requestName}/{target}");
    }

    [Test, Timeout(10_000)]
    [Arguments("\"functions\":[{\"name\":\"lookup\"}]", true)]
    [Arguments("\"functions\":[{\"name\":\"lookup\"}],\"tools\":null", true)]
    [Arguments("\"functions\":[{\"name\":\"lookup\"}],\"tools\":[]", false)]
    [Arguments("\"functions\":[],\"tools\":[{\"type\":\"function\",\"function\":{\"name\":\"lookup\"}}]", true)]
    public async Task ChatFallbackChecksToolsAfterLegacyUpgrade(string declarations, bool hasTools, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var profile = new ModelProfile(Oracle.GetProperty("targets").GetProperty("noTools")
            .Deserialize(CopilotModelsJsonContext.Default.CopilotModel)!);
        byte[] body = Encoding.UTF8.GetBytes($$"""
            {"model":"gpt-4.1","messages":[{"role":"user","content":"hi"}],{{declarations}}}
            """);

        await Assert.That(Rejection("chat", body, profile)).IsEqualTo(hasTools ? "unsupported-tools" : null);
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesSourceFallsBackAcrossWires(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ModelProfile Profile(string name) => new(Oracle.GetProperty("targets").GetProperty(name)
            .Deserialize(CopilotModelsJsonContext.Default.CopilotModel)!);
        byte[] body = Encoding.UTF8.GetBytes(
            """{"model":"claude-sonnet-5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""");
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true);
        using JsonProbeDocument probe = JsonProbeDocument.Probe(body);
        AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestFacts.Create(body, probe.Root, probe.HadBom);
        var options = new WireSelectionOptions();

        await Assert.That(OverloadFallbackEligibility.Rejection(facts, Profile("chatOnly"), options))
            .IsNull();
        await Assert.That(OverloadFallbackEligibility.Rejection(facts, Profile("messagesOnly"), options))
            .IsNull();
        await Assert.That(OverloadFallbackEligibility.Rejection(facts, Profile("responsesOnly"), options))
            .IsNull();
    }

    private static string? Rejection(string protocol, ReadOnlyMemory<byte> body, ModelProfile profile)
    {
        // The reference tables exercise the fallback facts directly, including some schema-only
        // differences from the staged Chat validator, e.g. response_format.type = text.
        if (protocol == "chat")
        {
            return OverloadFallbackEligibility.Rejection(OpenAiChatRequestScanner.ExtractFacts(body), profile);
        }

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true);
        using JsonProbeDocument probe = JsonProbeDocument.Probe(body);
        return protocol switch
        {
            "messages" => OverloadFallbackEligibility.Rejection(
                AnthropicMessagesRequestFacts.Create(body, probe.Root, probe.HadBom),
                profile,
                new WireSelectionOptions()),
            "responses" => OverloadFallbackEligibility.Rejection(
                OpenAiResponsesRequestScanner.Scan(body, parsed.Root!, parsed.HadBom, inputTokensMode: false, useFunctionApplyPatch: true),
                profile,
                new WireSelectionOptions()),
            _ => throw new InvalidOperationException($"Unknown fixture protocol: {protocol}"),
        };
    }

    private static JsonElement ReadOracle()
    {
        string path = Path.Combine(FixtureJson.FixtureDirectory("GenerativePipeline"), "OverloadFallback", "eligibility.oracle.json");
        using JsonDocument document = FixtureJson.ReadDocument(path);
        return document.RootElement.Clone();
    }
}
