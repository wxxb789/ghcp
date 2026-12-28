namespace Ghcp.Features.ModelCatalog;

/// <summary>The models a target catalog source produced, before the catalog indexes them.</summary>
public sealed record ModelCatalogLoadResult(IReadOnlyList<CopilotModel> Models);
