using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;

namespace Ghcp.CodecTests;

public sealed class ModelFamilyFallbackScopeTests
{
    private static async Task<ModelResolutionResult> ResolveCaseAsync(
        string caseName,
        string scopeName,
        CancellationToken ct)
    {
        JsonElement root = ModelRoutingFixture.Read("family-scope.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        ModelCatalog catalog = await ModelRoutingFixture.CreateCatalogAsync(
            root.GetProperty("catalogs").GetProperty(fixtureCase.GetProperty("catalog").GetString()!),
            ct);
        ModelResolver resolver = ModelRoutingFixture.CreateResolver(
            catalog,
            ModelRoutingFixture.BuildSelection(fixtureCase.GetProperty("env"), fixtureCase.GetProperty("file")));

        string request = fixtureCase.GetProperty("request").GetString()!;
        ModelResolutionScope scope = Enum.Parse<ModelResolutionScope>(scopeName);
        ModelResolutionResult result = resolver.Resolve(request, scope);

        JsonElement expected = fixtureCase.GetProperty("expected").GetProperty(scopeName);
        await Assert.That(result.RequestedModel).IsEqualTo(request).Because($"{caseName}/{scopeName}");
        await Assert.That(result.ResolvedModel).IsEqualTo(expected.GetProperty("resolved").GetString())
            .Because($"{caseName}/{scopeName}");
        await Assert.That(result.Changed).IsEqualTo(expected.GetProperty("changed").GetBoolean())
            .Because($"{caseName}/{scopeName}");
        await Assert.That(result.Reason.ToString()).IsEqualTo(expected.GetProperty("reason").GetString())
            .Because($"{caseName}/{scopeName}");
        JsonElement expectedModel = expected.GetProperty("model");
        if (expectedModel.ValueKind == JsonValueKind.Null)
        {
            await Assert.That(result.Model).IsNull().Because($"{caseName}/{scopeName}");
        }
        else
        {
            await Assert.That(result.Model).IsNotNull().Because($"{caseName}/{scopeName}");
            await Assert.That(result.Model!.Id.GetString()).IsEqualTo(expectedModel.GetString())
                .Because($"{caseName}/{scopeName}");
        }

        return result;
    }

    [Test, Timeout(10_000)]
    public async Task ChatScopeMapsSonnetFamily(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("chat-maps-sonnet", "Chat", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Steps.Count).IsEqualTo(1);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesScopeMapsFamily(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("responses-maps-family", "Responses", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesScopeMapsFamilyUnchanged(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("messages-maps-family", "Messages", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EnvironmentBeatsFileForChat(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("env-beats-file-chat", "Chat", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("env-opus-9");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FileBeatsDefaultForResponses(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("file-beats-default-responses", "Responses", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("file-sonnet-9");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownNonFamilyUnchangedInAllScopes(CancellationToken ct)
    {
        foreach (string scope in new[] { "Chat", "Messages", "Responses" })
        {
            ModelResolutionResult result = await ResolveCaseAsync("unknown-non-family", scope, ct);
            await Assert.That(result.ResolvedModel).IsEqualTo("gpt-unknown").Because(scope);
            await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact).Because(scope);
            await Assert.That(result.Steps.Count).IsEqualTo(0).Because(scope);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExactCatalogIdWinsOverFamilyPrefix(CancellationToken ct)
    {
        foreach (string scope in new[] { "Chat", "Responses" })
        {
            ModelResolutionResult result = await ResolveCaseAsync("exact-catalog-wins", scope, ct);
            await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-4-1-20250805").Because(scope);
            await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact).Because(scope);
            await Assert.That(result.Steps.Count).IsEqualTo(0).Because(scope);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DashDotNormalizedIdWinsOverFamily(CancellationToken ct)
    {
        foreach (string scope in new[] { "Chat", "Responses" })
        {
            ModelResolutionResult result = await ResolveCaseAsync("dashdot-normalized-wins", scope, ct);
            await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5").Because(scope);
            await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Normalized).Because(scope);
            await Assert.That(result.Steps.Count).IsEqualTo(1).Because(scope);
            await Assert.That(result.Steps[0].TagText).IsEqualTo("AUTO_CORRECT").Because(scope);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FamilyResolutionReportsFamilyReasonChangedAndMappedModel(CancellationToken ct)
    {
        ModelResolutionResult result = await ResolveCaseAsync("family-reason-and-model", "Messages", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(result.Changed).IsTrue();
        await Assert.That(result.Model).IsNotNull();
        await Assert.That(result.Model!.Id.GetString()).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Steps.Count).IsEqualTo(1);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
