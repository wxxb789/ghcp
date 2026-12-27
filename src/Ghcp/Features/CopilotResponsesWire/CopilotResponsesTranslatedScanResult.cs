using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>The facts read back from one encoded Messages -&gt; Responses body.</summary>
public sealed record CopilotResponsesTranslatedScanResult(
    string Model,
    IReadOnlySet<string> RootKeys,
    RequestFacts CompactionFacts,
    int CompactionRemovedCount,
    int PhaseCountAfterCompaction,
    bool VisionAfterCompaction);
