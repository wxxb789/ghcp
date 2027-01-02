using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>The S3 request path up to the rewrite: validation, facts and the CopilotMessagesWire plan.</summary>
internal sealed record MessagesRewriteRun(byte[] Body, CopilotMessagesPatchPlan Plan, RequestFacts? Facts)
{
    public static MessagesRewriteRun Prepare(byte[] body)
    {
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        AnthropicMessagesRequestFacts facts = validation.Facts
            ?? throw new InvalidOperationException("the request does not pass messages validation: " + Encoding.UTF8.GetString(body));
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            new ModelResolutionResult(facts.Model, facts.Model, model: null),
            Profile(),
            new CopilotRequestContext(),
            anthropicBetaHeader: null);
        return new MessagesRewriteRun(body, plan, facts.GenericFacts);
    }

    /// <summary>A short body verbatim, a large one as length and SHA-256.</summary>
    public static string Describe(ReadOnlySpan<byte> body) =>
        body.Length <= 4096
            ? Encoding.UTF8.GetString(body)
            : $"length={body.Length} sha256={Convert.ToHexStringLower(SHA256.HashData(body))}";

    /// <summary>Header lines with non-ASCII code units spelled out, so a lone surrogate survives the fixture.</summary>
    public static string Describe(IReadOnlyDictionary<string, string> headers) =>
        string.Concat(headers
            .OrderBy(header => header.Key, StringComparer.Ordinal)
            .SelectMany(header => header.Key + ": " + header.Value + "\n")
            .Select(unit => unit is >= ' ' and <= '~' or '\n' ? unit.ToString() : $"\\u{(int)unit:x4}"));

    private static ModelProfile Profile()
    {
        using var document = JsonDocument.Parse("""{"id":"claude-sonnet-4.5","max_output_tokens":64000}""");
        var model = new CopilotModel
        {
            Id = document.RootElement.GetProperty("id").Clone(),
            SupportedEndpoints = ["/v1/messages"],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports { AdaptiveThinking = true, ReasoningEffort = ["low", "medium", "high"] },
                Limits = new CopilotModelLimits { MaxOutputTokens = document.RootElement.GetProperty("max_output_tokens").Clone() },
            },
        };
        return new ModelProfile(model);
    }
}
