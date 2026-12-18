using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

public sealed class ModelResolutionResult
{
    public ModelResolutionResult(string requestedModel, string resolvedModel, CopilotModel? model)
    {
        RequestedModel = requestedModel;
        ResolvedModel = resolvedModel;
        Model = model;
    }

    public string RequestedModel { get; }

    public string ResolvedModel { get; }

    public CopilotModel? Model { get; }

    public bool Changed => !string.Equals(RequestedModel, ResolvedModel, StringComparison.Ordinal);
}
