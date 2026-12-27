using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ModelResolution;

public sealed class ModelResolutionResult
{
    public ModelResolutionResult(
        string requestedModel,
        string resolvedModel,
        CopilotModel? model,
        ModelResolutionReason reason = ModelResolutionReason.Exact,
        IReadOnlyList<ModelTraceStep>? steps = null)
    {
        RequestedModel = requestedModel;
        ResolvedModel = resolvedModel;
        Model = model;
        Reason = reason;
        Steps = steps ?? Array.Empty<ModelTraceStep>();
    }

    public string RequestedModel { get; }

    public string ResolvedModel { get; }

    public CopilotModel? Model { get; }

    public ModelResolutionReason Reason { get; }

    public IReadOnlyList<ModelTraceStep> Steps { get; }

    public bool Changed => !string.Equals(RequestedModel, ResolvedModel, StringComparison.Ordinal);
}
