using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;

namespace Ghcp.Benchmarks;

/// <summary>The model profiles the plan rows run with, so their plans match the product's.</summary>
internal static class BenchModels
{
    /// <summary>The S7 catalog entry (s7/upstream.responses.meta.json), reduced to what the plan reads.</summary>
    public static ModelProfile Gpt()
    {
        using var document = JsonDocument.Parse("""{"id":"gpt-4.1","max_output_tokens":32000}""");
        var model = new CopilotModel
        {
            Id = document.RootElement.GetProperty("id").Clone(),
            SupportedEndpoints = ["/responses"],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports(),
                Limits = new CopilotModelLimits
                {
                    MaxOutputTokens = document.RootElement.GetProperty("max_output_tokens").Clone(),
                },
            },
        };
        return new ModelProfile(model);
    }

    public static ModelProfile Claude()
    {
        using var document = JsonDocument.Parse("""{"id":"claude-sonnet-4.5","max_output_tokens":64000}""");
        var model = new CopilotModel
        {
            Id = document.RootElement.GetProperty("id").Clone(),
            SupportedEndpoints = ["/chat/completions", "/v1/messages"],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports
                {
                    AdaptiveThinking = true,
                    ReasoningEffort = ["low", "medium", "high"],
                },
                Limits = new CopilotModelLimits
                {
                    MaxOutputTokens = document.RootElement.GetProperty("max_output_tokens").Clone(),
                },
            },
        };
        return new ModelProfile(model);
    }
}
