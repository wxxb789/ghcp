namespace Ghcp.Features.ModelCatalog;

/// <summary>A 200 catalog body that cannot be indexed (ghc-proxy's cacheModels TypeError).</summary>
public sealed class ModelCatalogException : Exception
{
    public ModelCatalogException(string message)
        : base(message)
    {
    }
}
