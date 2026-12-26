using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ThreeByThreeMatrixTests
{
    public static IEnumerable<string> CaseNames()
    {
        using JsonDocument oracle = FixtureJson.ReadDocument(
            ResponsesChatBridgeFixture.DirectoryPath("selection.oracle.json"));
        foreach (JsonProperty property in oracle.RootElement.GetProperty("cells").EnumerateObject())
        {
            yield return property.Name;
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task SelectionMatchesPinnedReference(string caseName, CancellationToken ct)
    {
        using JsonDocument oracle = FixtureJson.ReadDocument(
            ResponsesChatBridgeFixture.DirectoryPath("selection.oracle.json"));
        JsonElement root = oracle.RootElement;
        JsonElement cell = root.GetProperty("cells").GetProperty(caseName);
        string client = cell.GetProperty("client").GetString()!;
        string model = cell.GetProperty("model").GetString()!;
        JsonElement payload = cell.GetProperty("payload");
        byte[] body = Encoding.UTF8.GetBytes(payload.GetRawText());

        RequestFacts facts;
        ModelResolutionScope scope;
        ClientProtocol protocol;
        switch (client)
        {
            case "chat":
                {
                    var validation = OpenAiChatRequestValidator.Validate(body, "application/json");
                    await Assert.That(validation.Error).IsNull().Because(caseName);
                    facts = validation.Facts!.GenericFacts;
                    scope = ModelResolutionScope.Chat;
                    protocol = ClientProtocol.OpenAiChat;
                    break;
                }

            case "messages":
                {
                    var validation = AnthropicMessagesRequestValidator.Validate(body, "application/json");
                    await Assert.That(validation.Error).IsNull().Because(caseName);
                    facts = validation.Facts!.GenericFacts;
                    scope = ModelResolutionScope.Messages;
                    protocol = ClientProtocol.AnthropicMessages;
                    break;
                }

            default:
                {
                    OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(body, "application/json", true);
                    await Assert.That(validation.Error).IsNull().Because(caseName);
                    facts = validation.Facts!.GenericFacts;
                    scope = ModelResolutionScope.Responses;
                    protocol = ClientProtocol.OpenAiResponses;
                    break;
                }
        }

        ModelResolver resolver = await ResponsesChatBridgeFixture.CatalogResolverAsync(root.GetProperty("catalog"), ct);
        ModelResolutionResult resolution = resolver.Resolve(model, scope);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        WireSelection selected = WireSelector.Select(protocol, facts, profile);
        await AssertOutcome(caseName, selected, cell.GetProperty("default"));

        if (client == "responses" && cell.TryGetProperty("flagged", out JsonElement flagged))
        {
            WireSelection enabled = WireSelector.Select(protocol, facts, profile, new WireSelectionOptions(true));
            await AssertOutcome($"{caseName} (flag on)", enabled, flagged);
        }
    }

    private static async Task AssertOutcome(string caseName, WireSelection selected, JsonElement expected)
    {
        int status = selected.Rejection?.HttpStatus ?? 200;
        await Assert.That(status).IsEqualTo(expected.GetProperty("status").GetInt32()).Because(caseName);
        await Assert.That(selected.Decision.Tier.ToString()).IsEqualTo(expected.GetProperty("tier").GetString()).Because(caseName);
        await Assert.That(selected.Decision.Wire.ToString()).IsEqualTo(expected.GetProperty("wire").GetString()).Because(caseName);
        await Assert.That(selected.Decision.ClientProtocol.ToString()).IsEqualTo(expected.GetProperty("clientProtocol").GetString()).Because(caseName);
        string pathLabel = selected.Decision.Wire switch
        {
            UpstreamWire.CopilotChat => "/chat/completions",
            UpstreamWire.CopilotMessages => "/v1/messages",
            _ => "/responses",
        };
        await Assert.That(pathLabel).IsEqualTo(expected.GetProperty("pathLabel").GetString()).Because(caseName);

        JsonElement rejection = expected.GetProperty("rejection");
        if (selected.Rejection is { } error)
        {
            await Assert.That(rejection.ValueKind).IsEqualTo(JsonValueKind.Object).Because(caseName);
            await Assert.That(error.HttpStatus).IsEqualTo(rejection.GetProperty("httpStatus").GetInt32()).Because(caseName);
            await Assert.That(error.Kind.ToString()).IsEqualTo(rejection.GetProperty("kind").GetString()).Because(caseName);
            await Assert.That(error.Message).IsEqualTo(rejection.GetProperty("message").GetString()).Because(caseName);
            await Assert.That(error.Param).IsEqualTo(rejection.GetProperty("param").GetString()).Because(caseName);
            string? code = rejection.GetProperty("code").ValueKind == JsonValueKind.Null
                ? null : rejection.GetProperty("code").GetString();
            await Assert.That(error.Code).IsEqualTo(code).Because(caseName);
        }
        else
        {
            await Assert.That(rejection.ValueKind).IsEqualTo(JsonValueKind.Null).Because(caseName);
        }
    }
}
