using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.CopilotResponsesWire;

public static partial class CopilotResponsesRequestEncoder
{
    private static CopilotResponsesTranslatedFacts BuildFacts(
        ReadOnlyMemory<byte> body,
        InputScan scan,
        ConversationRequest request)
    {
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
        };
    }
}
