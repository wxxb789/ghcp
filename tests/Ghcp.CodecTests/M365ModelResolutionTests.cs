using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365Target;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using CatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.CodecTests;

public sealed class M365ModelResolutionTests
{
    [Test, Timeout(10_000)]
    public async Task OpusFamilyMapsToOpus55(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-opus-4.5", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(result.Model).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SonnetFamilyMapsToSonnet55(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-sonnet-4-20250514", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HaikuFamilyMapsToHaiku55(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-haiku-4.5", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExactCatalogIdWinsOverFamily(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-opus-5", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact);
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NormalizedCatalogIdResolvesBeforeFamily(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-sonnet-5-5", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Normalized);
        await Assert.That(result.Steps.Single().TagText).IsEqualTo("AUTO_CORRECT");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GptIdRemainsUnresolvedOnM365(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("gpt-4.1", ModelResolutionScope.Responses);

        await Assert.That(result.ResolvedModel).IsEqualTo("gpt-4.1");
        await Assert.That(result.Model).IsNull();
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownClaudePrefixStaysUnmappedOnM365(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-unknown-1", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-unknown-1");
        await Assert.That(result.Model).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesScopeUsesM365FamilyMap(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-sonnet-4.6", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesScopeUsesM365FamilyMap(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-opus-4.7", ModelResolutionScope.Responses);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OutputFormatScopeUsesMessagesM365FamilyMap(CancellationToken ct)
    {
        ModelResolutionResult result = Resolver().Resolve("claude-haiku-4.5", ModelResolutionScope.Messages);

        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-5.5");
        await Assert.That(result.Steps.Single().TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static ModelResolver Resolver()
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        var dispatcher = new UpstreamDispatcher(
            new CatalogHttpClientFactory(handler),
            CopilotHeaders.FallbackEditorVersion);
        var catalog = new CatalogCache(dispatcher, new CatalogBearerSource());
        catalog.Publish(M365CatalogFallbacks.Models);
        var table = new AccountRuntimeTable();
        table.ConfigureLegacy(new AccountRuntime
        {
            Name = "m365",
            TargetKind = AccountTargetKind.M365,
            GitHubToken = null,
            GitHubApiBaseUrl = null,
            Bearer = null!,
            Catalog = catalog,
            Queue = null!,
            Dispatcher = dispatcher,
            M365 = new M365TargetState(),
        });
        var githubFallback = new ModelFallbackSelection
        {
            ClaudeOpus = new Sourced<string?>("github-opus-default", GhcpOptionSource.Environment),
            ClaudeSonnet = new Sourced<string?>("github-sonnet-default", GhcpOptionSource.Environment),
            ClaudeHaiku = new Sourced<string?>("github-haiku-default", GhcpOptionSource.Environment),
        };
        return new ModelResolver(new AccountRuntimeAccessor(table), githubFallback);
    }
}
