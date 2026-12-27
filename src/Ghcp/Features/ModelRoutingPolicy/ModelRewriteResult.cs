using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ModelRoutingPolicy;

public sealed record ModelRewriteResult(
    string OriginalModel,
    string Model,
    ModelRewriteReason Reason,
    ModelTraceStep? Step);
