using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

/// <summary>Validate, plan and rewrite one Responses body, as the pipeline does.</summary>
internal static class ResponsesRewriteRun
{
    public static OpenAiResponsesValidationResult Validate(byte[] body) =>
        OpenAiResponsesRequestValidator.Validate(body, "application/json", useFunctionApplyPatch: true);

    public static CopilotResponsesPatchPlan Plan(OpenAiResponsesRequestFacts facts) =>
        CopilotResponsesPatchPlan.Build(
            facts,
            new ModelResolutionResult(facts.Model, facts.Model, model: null),
            new ModelProfile(new CopilotModel
            {
                Id = JsonElement.Parse("\"gpt-4.1\""),
                SupportedEndpoints = ["/responses"],
                Capabilities = new CopilotModelCapabilities { Supports = new CopilotModelSupports(), Limits = new CopilotModelLimits() },
            }),
            new CopilotRequestContext());

    public static byte[] Rewrite(byte[] body, CopilotResponsesPatchPlan plan, RequestFacts facts)
    {
        using var buffer = new JsonRewriteBuffer(body.Length + 64);
        return JsonStreamRewriter.RewriteInto(body, plan.RequestOps, facts, headers: null, buffer).Body.ToArray();
    }

    /// <summary>The whole observable outcome of a request: the error, or the upstream bytes and headers.</summary>
    public static string Describe(byte[] body)
    {
        OpenAiResponsesValidationResult validation = Validate(body);
        if (validation.Error is { } error)
        {
            return Describe(error);
        }

        try
        {
            CopilotResponsesPatchPlan plan = Plan(validation.Facts!);
            string headers = string.Join(";", plan.Headers.OrderBy(pair => pair.Key, StringComparer.Ordinal));
            string effects = string.Join(";", plan.Effects);
            return $"{Bytes(Rewrite(body, plan, validation.Facts!.GenericFacts))}\n{headers}\n{effects}";
        }
        catch (ProxyErrorException exception)
        {
            return Describe(exception.Error);
        }
    }

    private static string Describe(ProxyError error)
    {
        var text = new StringBuilder($"{error.HttpStatus}|{error.Message}|{error.Param}|{error.Code}");
        foreach (ProxyErrorDetail detail in error.Details ?? [])
        {
            text.Append('\n').AppendJoin('.', detail.Path.Select(segment => segment is int ? $"#{segment}" : segment))
                .Append('|').Append(detail.Message).Append('|').Append(detail.Code).Append('|').Append(detail.Expected);
        }

        return text.ToString();
    }

    private static string Bytes(byte[] value) => value.Length <= 2048
        ? Convert.ToBase64String(value)
        : $"{value.Length}:{Convert.ToHexString(SHA256.HashData(value))}";
}
