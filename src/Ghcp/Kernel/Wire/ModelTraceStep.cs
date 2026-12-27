namespace Ghcp.Kernel.Wire;

/// <summary>One model mapping step: the tag plus the model ids before and after the transform.</summary>
public sealed record ModelTraceStep(ModelTraceTag Tag, string From, string To)
{
    public string TagText => Tag switch
    {
        ModelTraceTag.ConfigRewrite => "CONFIG_REWRITE",
        ModelTraceTag.AutoCorrect => "AUTO_CORRECT",
        ModelTraceTag.ModelResolve => "MODEL_RESOLVE",
        ModelTraceTag.Compact => "COMPACT",
        ModelTraceTag.OverloadFallback => "OVERLOAD_FALLBACK",
        _ => throw new ArgumentOutOfRangeException(nameof(Tag)),
    };
}
