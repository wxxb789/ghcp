using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.WireSelection;

public static class CopilotFidelityTable
{
    public static bool CanServeNativeMessages(RequestFacts facts, ModelProfile profile, bool hasFormat) =>
        profile.SupportsEndpoint("/v1/messages")
        && (!hasFormat
            || (profile.SupportsOutputConfig
                && profile.SupportsStructuredOutputs
                && !facts.OutputConfigFormatStrict
                && !facts.OutputConfigFormatDescription));
}
