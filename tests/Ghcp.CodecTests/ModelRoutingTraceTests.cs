using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ModelRoutingTraceTests
{
    private static async Task<ModelCatalog> CatalogAsync(string models, CancellationToken ct) =>
        await ModelRoutingFixture.CreateCatalogAsync(JsonElement.Parse(models), ct);

    private static async Task<(ModelCatalog Catalog, ModelResolver Resolver)> ResolverAsync(
        string models,
        CancellationToken ct)
    {
        ModelCatalog catalog = await CatalogAsync(models, ct);
        return (catalog, ModelRoutingFixture.CreateResolver(catalog));
    }

    [Test, Timeout(10_000)]
    public async Task ExactModelHasNoSteps(CancellationToken ct)
    {
        const string models = """
            [{"id":"gpt-4.1","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}}]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        ModelResolutionResult routing = ModelRoutingResolver.Resolve(
            resolver,
            catalog,
            ModelRoutingOptions.Empty,
            "gpt-4.1",
            ModelResolutionScope.Chat,
            messagesFacts: null);
        await Assert.That(routing.ResolvedModel).IsEqualTo("gpt-4.1");
        await Assert.That(routing.Reason).IsEqualTo(ModelResolutionReason.Exact);
        await Assert.That(routing.Steps.Count).IsEqualTo(0);

        ModelResolutionResult direct = resolver.Resolve("gpt-4.1", ModelResolutionScope.Chat);
        await Assert.That(direct.Steps.Count).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RewriteRecordsConfigRewrite(CancellationToken ct)
    {
        const string models = """
            [{"id":"gpt-4.1","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}}]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        var options = new ModelRoutingOptions(
            [new ModelRewrite("legacy-model", "gpt-4.1")],
            SmallModel: null,
            CompactUseSmallModel: false);
        ModelResolutionResult result = ModelRoutingResolver.Resolve(
            resolver,
            catalog,
            options,
            "legacy-model",
            ModelResolutionScope.Chat,
            messagesFacts: null);
        await Assert.That(result.ResolvedModel).IsEqualTo("gpt-4.1");
        await Assert.That(result.Steps.Count).IsEqualTo(1);
        await Assert.That(result.Steps[0].Tag).IsEqualTo(ModelTraceTag.ConfigRewrite);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("CONFIG_REWRITE");
        await Assert.That(result.Steps[0].From).IsEqualTo("legacy-model");
        await Assert.That(result.Steps[0].To).IsEqualTo("gpt-4.1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DashDotRecordsAutoCorrect(CancellationToken ct)
    {
        const string models = """
            [{"id":"gpt-4.1","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}}]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        ModelResolutionResult result = ModelRoutingResolver.Resolve(
            resolver,
            catalog,
            ModelRoutingOptions.Empty,
            "gpt-4-1",
            ModelResolutionScope.Chat,
            messagesFacts: null);
        await Assert.That(result.ResolvedModel).IsEqualTo("gpt-4.1");
        await Assert.That(result.Steps.Count).IsEqualTo(1);
        await Assert.That(result.Steps[0].Tag).IsEqualTo(ModelTraceTag.AutoCorrect);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("AUTO_CORRECT");
        await Assert.That(result.Steps[0].From).IsEqualTo("gpt-4-1");
        await Assert.That(result.Steps[0].To).IsEqualTo("gpt-4.1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FamilyRecordsModelResolveOnChatAndResponses(CancellationToken ct)
    {
        const string models = """
            [{"id":"claude-sonnet-5.5","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{},"limits":{}}}]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        foreach (ModelResolutionScope scope in new[] { ModelResolutionScope.Chat, ModelResolutionScope.Responses })
        {
            ModelResolutionResult result = ModelRoutingResolver.Resolve(
                resolver,
                catalog,
                ModelRoutingOptions.Empty,
                "claude-sonnet-4-5-20250929",
                scope,
                messagesFacts: null);
            await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5").Because(scope.ToString());
            await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family).Because(scope.ToString());
            await Assert.That(result.Steps.Count).IsEqualTo(1).Because(scope.ToString());
            await Assert.That(result.Steps[0].Tag).IsEqualTo(ModelTraceTag.ModelResolve).Because(scope.ToString());
            await Assert.That(result.Steps[0].TagText).IsEqualTo("MODEL_RESOLVE").Because(scope.ToString());
            await Assert.That(result.Steps[0].From).IsEqualTo("claude-sonnet-4-5-20250929").Because(scope.ToString());
            await Assert.That(result.Steps[0].To).IsEqualTo("claude-sonnet-5.5").Because(scope.ToString());
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompactTraceComesAfterRewrite(CancellationToken ct)
    {
        const string models = """
            [
              {"id":"claude-sonnet-4.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{},"limits":{}}},
              {"id":"claude-haiku-4.5","supported_endpoints":["/chat/completions","/v1/messages"],"capabilities":{"supports":{},"limits":{}}}
            ]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        var options = new ModelRoutingOptions(
            [new ModelRewrite("legacy-compact", "claude-sonnet-4.5")],
            SmallModel: "claude-haiku-4.5",
            CompactUseSmallModel: true);
        var facts = new MessagesRoutingFacts(
            CompactSystemPromptStart: true,
            HasTools: false,
            HasThinking: false,
            HasVision: false,
            BetaExtendsContext: false);
        ModelResolutionResult result = ModelRoutingResolver.Resolve(
            resolver,
            catalog,
            options,
            "legacy-compact",
            ModelResolutionScope.Messages,
            facts);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-4.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact);
        await Assert.That(result.Steps.Count).IsEqualTo(2);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("CONFIG_REWRITE");
        await Assert.That(result.Steps[0].From).IsEqualTo("legacy-compact");
        await Assert.That(result.Steps[0].To).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(result.Steps[1].Tag).IsEqualTo(ModelTraceTag.Compact);
        await Assert.That(result.Steps[1].TagText).IsEqualTo("COMPACT");
        await Assert.That(result.Steps[1].From).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(result.Steps[1].To).IsEqualTo("claude-haiku-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TagTextMappingAndStepOrder(CancellationToken ct)
    {
        await Assert.That(new ModelTraceStep(ModelTraceTag.ConfigRewrite, "a", "b").TagText).IsEqualTo("CONFIG_REWRITE");
        await Assert.That(new ModelTraceStep(ModelTraceTag.AutoCorrect, "a", "b").TagText).IsEqualTo("AUTO_CORRECT");
        await Assert.That(new ModelTraceStep(ModelTraceTag.ModelResolve, "a", "b").TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(new ModelTraceStep(ModelTraceTag.Compact, "a", "b").TagText).IsEqualTo("COMPACT");
        await Assert.That(new ModelTraceStep(ModelTraceTag.OverloadFallback, "a", "b").TagText).IsEqualTo("OVERLOAD_FALLBACK");

        const string models = """
            [{"id":"claude-sonnet-5.5","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}}]
            """;
        (ModelCatalog catalog, ModelResolver resolver) = await ResolverAsync(models, ct);
        var options = new ModelRoutingOptions(
            [new ModelRewrite("legacy-claude", "claude-sonnet-4-5-20250929")],
            SmallModel: null,
            CompactUseSmallModel: false);
        ModelResolutionResult result = ModelRoutingResolver.Resolve(
            resolver,
            catalog,
            options,
            "legacy-claude",
            ModelResolutionScope.Chat,
            messagesFacts: null);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Steps.Count).IsEqualTo(2);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("CONFIG_REWRITE");
        await Assert.That(result.Steps[0].From).IsEqualTo("legacy-claude");
        await Assert.That(result.Steps[0].To).IsEqualTo("claude-sonnet-4-5-20250929");
        await Assert.That(result.Steps[1].TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(result.Steps[1].From).IsEqualTo("claude-sonnet-4-5-20250929");
        await Assert.That(result.Steps[1].To).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
