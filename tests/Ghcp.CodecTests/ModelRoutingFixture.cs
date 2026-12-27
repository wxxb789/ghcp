using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.CodecTests;

internal static class ModelRoutingFixture
{
    internal const string RoutingDirectory = "ModelRoutingPolicy";

    internal static string DirectoryPath => FixtureJson.FixtureDirectory(RoutingDirectory, "Routing");

    internal static JsonElement Read(string fileName) =>
        JsonElement.Parse(
            File.ReadAllText(Path.Combine(DirectoryPath, fileName), Encoding.UTF8),
            new JsonDocumentOptions { MaxDepth = 1032 });

    internal static async Task<ModelCatalog> CreateCatalogAsync(JsonElement catalog, CancellationToken ct)
    {
        string modelsJson = "{\"data\":" + catalog.GetRawText() + "}";
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var modelCatalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await modelCatalog.InitializeAsync(ct);
        return modelCatalog;
    }

    internal static ModelResolver CreateResolver(ModelCatalog catalog, ModelFallbackSelection? fallback = null) =>
        new(CodecRuntimeFixture.Accessor(catalog), fallback ?? ModelFallbackSelection.CreateDefault());

    internal static ModelFallbackSelection BuildSelection(JsonElement env, JsonElement file)
    {
        ModelFallbackSelection defaults = ModelFallbackSelection.CreateDefault();
        return new ModelFallbackSelection
        {
            ClaudeOpus = Choose(defaults.ClaudeOpus, env, "MODEL_FALLBACK_CLAUDE_OPUS", file, "claudeOpus"),
            ClaudeSonnet = Choose(defaults.ClaudeSonnet, env, "MODEL_FALLBACK_CLAUDE_SONNET", file, "claudeSonnet"),
            ClaudeHaiku = Choose(defaults.ClaudeHaiku, env, "MODEL_FALLBACK_CLAUDE_HAIKU", file, "claudeHaiku"),
        };
    }

    private static Sourced<string?> Choose(
        Sourced<string?> current,
        JsonElement env,
        string envName,
        JsonElement file,
        string fileName)
    {
        if (env.ValueKind == JsonValueKind.Object
            && env.TryGetProperty(envName, out JsonElement envValue)
            && envValue.ValueKind == JsonValueKind.String
            && envValue.GetString() is { Length: > 0 } environment)
        {
            return new Sourced<string?>(environment, GhcpOptionSource.Environment);
        }

        if (file.ValueKind == JsonValueKind.Object
            && file.TryGetProperty(fileName, out JsonElement fileValue)
            && fileValue.ValueKind == JsonValueKind.String
            && fileValue.GetString() is { Length: > 0 } configured)
        {
            return new Sourced<string?>(configured, GhcpOptionSource.ConfigFile);
        }

        return current;
    }

    internal static MessagesRoutingFacts MessagesFacts(JsonElement request, string? beta)
    {
        byte[] body = Encoding.UTF8.GetBytes(request.GetRawText());
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            acceptToolReference: false);
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("fixture request is invalid: " + validation.Error);
        }

        AnthropicMessagesRequestFacts facts = validation.Facts;
        return new MessagesRoutingFacts(
            facts.CompactSystemPromptStart,
            facts.HasTools,
            facts.ThinkingPresent,
            facts.FallbackVision,
            ContextBetaParser.ExtendsContext(beta));
    }

    internal static ModelRoutingOptions Options(string? smallModel, bool compactUseSmallModel) =>
        new(Array.Empty<ModelRewrite>(), smallModel, compactUseSmallModel);
}
