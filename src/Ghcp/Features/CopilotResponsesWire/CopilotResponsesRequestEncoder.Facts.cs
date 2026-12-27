using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

public static partial class CopilotResponsesRequestEncoder
{
    private static readonly IReadOnlySet<string> KnownRootKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "model",
        "input",
        "instructions",
        "temperature",
        "top_p",
        "max_output_tokens",
        "metadata",
        "stream",
        "store",
        "parallel_tool_calls",
    };

    private static CopilotResponsesTranslatedFacts BuildFacts(
        ReadOnlyMemory<byte> body,
        InputScan scan,
        ConversationRequest request,
        RequestPolicyOptions policies)
    {
        if (!policies.ResponsesApiAutoCompactInput
            && !policies.ResponsesApiAutoContextManagement
            && policies.ResponsesApiParameterFilters.Count == 0)
        {
            return new CopilotResponsesTranslatedFacts
            {
                PhaseCount = scan.PhaseCount,
                PhaseCountAfterCompaction = scan.PhaseCount,
                Model = request.ResolvedModel,
                RootKeys = KnownRootKeys,
                MaxOutputTokens = request.Generation.MaxOutputTokens,
                StreamNull = request.Streaming.Stream is null,
                StreamTrue = request.Streaming.Stream == true,
                TemperaturePresent = true,
                TopPPresent = true,
                HasAgentInitiator = scan.HasAgentInitiator,
                Vision = scan.Vision,
                VisionAfterCompaction = scan.Vision,
            };
        }

        CopilotResponsesTranslatedScanResult scanned = CopilotResponsesTranslatedScan.Scan(body);
        return new CopilotResponsesTranslatedFacts
        {
            PhaseCount = scan.PhaseCount,
            PhaseCountAfterCompaction = scanned.PhaseCountAfterCompaction,
            Model = scanned.Model,
            RootKeys = scanned.RootKeys,
            CompactionFacts = scanned.CompactionFacts,
            CompactionRemovedCount = scanned.CompactionRemovedCount,
            MaxOutputTokens = request.Generation.MaxOutputTokens,
            StreamNull = request.Streaming.Stream is null,
            StreamTrue = request.Streaming.Stream == true,
            TemperaturePresent = scanned.RootKeys.Contains("temperature"),
            TopPPresent = scanned.RootKeys.Contains("top_p"),
            HasAgentInitiator = scan.HasAgentInitiator,
            Vision = scan.Vision,
            VisionAfterCompaction = scanned.VisionAfterCompaction,
        };
    }
}
