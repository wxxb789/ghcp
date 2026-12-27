using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class AcceptToolReferencePolicyTests
{
    private static JsonElement Root() => RequestPolicyFixture.Read("accept-tool-reference.cases.json");

    private static byte[] RequestBytes(JsonElement root) =>
        Encoding.UTF8.GetBytes(root.GetProperty("request").GetRawText());

    private static async Task<(ModelResolutionResult Resolution, ModelProfile Profile)> ResolutionAsync(
        JsonElement root,
        string model,
        CancellationToken ct)
    {
        ModelCatalog catalog = await ModelRoutingFixture.CreateCatalogAsync(root.GetProperty("catalog"), ct);
        ModelResolver resolver = ModelRoutingFixture.CreateResolver(catalog);
        ModelResolutionResult resolution = resolver.Resolve(model, ModelResolutionScope.Messages);
        return (resolution, new ModelProfile(resolution.Model, resolution.Reason));
    }

    private static bool ContainsString(JsonElement node, string value)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                return node.EnumerateObject().Any(property => ContainsString(property.Value, value));
            case JsonValueKind.Array:
                return node.EnumerateArray().Any(item => ContainsString(item, value));
            case JsonValueKind.String:
                return string.Equals(node.GetString(), value, StringComparison.Ordinal);
            default:
                return false;
        }
    }

    private static bool ContainsObjectWith(JsonElement node, string typeValue, string? nameProperty, string? nameValue)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                if (node.TryGetProperty("type", out JsonElement type)
                    && type.ValueKind == JsonValueKind.String
                    && string.Equals(type.GetString(), typeValue, StringComparison.Ordinal)
                    && (nameProperty is null
                        || (node.TryGetProperty(nameProperty, out JsonElement name)
                            && name.ValueKind == JsonValueKind.String
                            && string.Equals(name.GetString(), nameValue, StringComparison.Ordinal))))
                {
                    return true;
                }

                return node.EnumerateObject().Any(property => ContainsObjectWith(property.Value, typeValue, nameProperty, nameValue));
            case JsonValueKind.Array:
                return node.EnumerateArray().Any(item => ContainsObjectWith(item, typeValue, nameProperty, nameValue));
            default:
                return false;
        }
    }

    private static IEnumerable<ConversationPart.ToolReferencePart> ToolReferences(IEnumerable<ConversationPart> parts)
    {
        foreach (ConversationPart part in parts)
        {
            if (part is ConversationPart.ToolReferencePart reference)
            {
                yield return reference;
            }
            else if (part is ConversationPart.ToolResultPart result)
            {
                foreach (ConversationPart.ToolReferencePart nested in ToolReferences(result.Parts))
                {
                    yield return nested;
                }
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task ValidatorRejectsToolReferenceBlockByDefault(CancellationToken ct)
    {
        JsonElement root = Root();
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("validator-reject");
        JsonElement expected = fixtureCase.GetProperty("expected");
        bool accept = fixtureCase.GetProperty("accept").GetBoolean();

        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            RequestBytes(root),
            "application/json",
            accept);

        await Assert.That(validation.Error).IsNotNull();
        await Assert.That(validation.Error!.HttpStatus).IsEqualTo(expected.GetProperty("status").GetInt32());
        ProxyErrorDetail detail = validation.Error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo(expected.GetProperty("code").GetString());
        await Assert.That(detail.Message).IsEqualTo(expected.GetProperty("message").GetString());
        string expectedPath = string.Join(",", expected.GetProperty("path").EnumerateArray().Select(static item =>
            item.ValueKind == JsonValueKind.Number ? item.GetInt32().ToString() : item.GetString()!));
        await Assert.That(string.Join(",", detail.Path.Select(static item => item.ToString())))
            .IsEqualTo(expectedPath);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ValidatorAcceptsToolReferenceWithFlag(CancellationToken ct)
    {
        JsonElement root = Root();
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("validator-accept");
        JsonElement expected = fixtureCase.GetProperty("expected");
        bool accept = fixtureCase.GetProperty("accept").GetBoolean();
        byte[] body = RequestBytes(root);

        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            accept);

        await Assert.That(validation.Error).IsNull();
        await Assert.That(expected.GetProperty("status").GetInt32()).IsEqualTo(200);
        (ConversationRequest request, _, RequestBufferLease lease) =
            await RequestPolicyFixture.DecodeAsync(body, accept, "native-messages", ct);
        using RequestBufferLease held = lease;
        ConversationPart.ToolReferencePart? reference =
            ToolReferences(request.Turns.SelectMany(static turn => turn.Parts)).SingleOrDefault();
        await Assert.That(reference).IsNotNull();
        await Assert.That(reference!.Name.Decode()).IsEqualTo(expected.GetProperty("toolName").GetString());
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CountTokensValidatorRejectsAndAcceptsByFlag(CancellationToken ct)
    {
        JsonElement root = Root();
        byte[] body = RequestBytes(root);
        JsonElement rejectedCase = root.GetProperty("cases").GetProperty("count-reject");
        JsonElement rejectedExpected = rejectedCase.GetProperty("expected");
        AnthropicMessagesValidationResult rejected = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            rejectedCase.GetProperty("accept").GetBoolean(),
            AnthropicMessagesValidationMode.CountTokens);
        await Assert.That(rejected.Error).IsNotNull();
        await Assert.That(rejected.Error!.HttpStatus).IsEqualTo(rejectedExpected.GetProperty("status").GetInt32());
        ProxyErrorDetail detail = rejected.Error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo(rejectedExpected.GetProperty("code").GetString());
        await Assert.That(detail.Message).IsEqualTo(rejectedExpected.GetProperty("message").GetString());

        JsonElement acceptedCase = root.GetProperty("cases").GetProperty("count-accept");
        AnthropicMessagesValidationResult accepted = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            acceptedCase.GetProperty("accept").GetBoolean(),
            AnthropicMessagesValidationMode.CountTokens);
        await Assert.That(accepted.Error).IsNull();
        await Assert.That(acceptedCase.GetProperty("expected").GetProperty("status").GetInt32()).IsEqualTo(200);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesToResponsesFlattensToolReferenceAndEffect(CancellationToken ct)
    {
        JsonElement root = Root();
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("responses-flatten");
        JsonElement expected = fixtureCase.GetProperty("expected");
        string model = fixtureCase.GetProperty("model").GetString()!;
        (_, ModelProfile profile) = await ResolutionAsync(root, model, ct);
        (ConversationRequest request, _, RequestBufferLease lease) =
            await RequestPolicyFixture.DecodeAsync(RequestBytes(root), acceptToolReference: true, model, ct);
        using RequestBufferLease held = lease;

        CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, profile);
        using JsonDocument document = JsonDocument.Parse(encoded.Body);
        await Assert.That(ContainsString(document.RootElement, expected.GetProperty("flattened").GetString()!))
            .IsTrue();
        await Assert.That(ContainsObjectWith(document.RootElement, "tool_reference", null, null)).IsFalse();
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(encoded.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because(string.Join(", ", encoded.Effects));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesToChatFlattensToolReferenceAndEffect(CancellationToken ct)
    {
        JsonElement root = Root();
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("chat-flatten");
        JsonElement expected = fixtureCase.GetProperty("expected");
        string model = fixtureCase.GetProperty("model").GetString()!;
        (ConversationRequest request, _, RequestBufferLease lease) =
            await RequestPolicyFixture.DecodeAsync(RequestBytes(root), acceptToolReference: true, model, ct);
        using RequestBufferLease held = lease;

        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(request);
        using JsonDocument document = JsonDocument.Parse(encoded.Body);
        JsonElement toolMessage = document.RootElement.GetProperty("messages")
            .EnumerateArray()
            .Single(static message => message.GetProperty("role").GetString() == "tool");
        await Assert.That(toolMessage.GetProperty("content").GetString())
            .IsEqualTo(expected.GetProperty("flattened").GetString());
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(encoded.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because(string.Join(", ", encoded.Effects));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NativeMessagesKeepsRawToolReferenceBlock(CancellationToken ct)
    {
        JsonElement root = Root();
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("native-keeps");
        JsonElement expected = fixtureCase.GetProperty("expected");
        string model = fixtureCase.GetProperty("model").GetString()!;
        byte[] body = RequestBytes(root);
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            acceptToolReference: true);
        await Assert.That(validation.Error).IsNull();
        AnthropicMessagesRequestFacts facts = validation.Facts!;
        (ModelResolutionResult resolution, ModelProfile profile) = await ResolutionAsync(root, model, ct);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            resolution,
            profile,
            CopilotRequestContext.Read(new Microsoft.AspNetCore.Http.HeaderDictionary()),
            anthropicBetaHeader: null);
        string rewritten = await RequestPolicyFixture.RewriteBothAsync(body, plan.RequestOps, facts.GenericFacts);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(ContainsObjectWith(
                document.RootElement,
                expected.GetProperty("type").GetString()!,
                "tool_name",
                expected.GetProperty("toolName").GetString()!))
            .IsTrue();
        await Assert.That(rewritten.Contains("[tool reference: lookup]", StringComparison.Ordinal)).IsFalse();
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That((plan.Effects ?? []).SequenceEqual(expectedEffects)).IsTrue()
            .Because(string.Join(", ", plan.Effects ?? []));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
