namespace Ghcp.Kernel.Wire;

/// <summary>The model transform tags ghc-proxy logs (`lib/request-logger.ts`, `ModelTransformTag`).</summary>
public enum ModelTraceTag
{
    ConfigRewrite,
    AutoCorrect,
    ModelResolve,
    Compact,
    OverloadFallback,
}
