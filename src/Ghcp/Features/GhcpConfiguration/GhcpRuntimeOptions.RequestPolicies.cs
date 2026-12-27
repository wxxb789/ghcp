namespace Ghcp.Features.GhcpConfiguration;

public sealed partial class GhcpRuntimeOptions
{
    public GhcpRuntimeOptions()
    {
    }

    internal GhcpRuntimeOptions(GhcpConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        AcceptToolReference = file.EffectiveAcceptToolReference;
        ModelReasoningEfforts = file.EffectiveModelReasoningEfforts;
        ResponsesApiAutoCompactInput = file.EffectiveResponsesApiAutoCompactInput;
        ResponsesApiAutoContextManagement = file.EffectiveResponsesApiAutoContextManagement;
        ResponsesApiContextManagementModels = file.EffectiveResponsesApiContextManagementModels;
        ResponsesApiParameterFilters = file.EffectiveResponsesApiParameterFilters;
        ResponsesApiParameterFiltersReplaceDefault = file.EffectiveResponsesApiParameterFiltersReplaceDefault;
    }
}
