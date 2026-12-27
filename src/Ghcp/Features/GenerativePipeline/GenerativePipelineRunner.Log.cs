using Ghcp.Features.CopilotMessagesWire;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    [LoggerMessage(
        EventId = 6001,
        Level = LogLevel.Warning,
        Message = "Dropped top_p={TopP}: Copilot rejects temperature and top_p together on /v1/messages. Keeping temperature={Temperature}.")]
    private static partial void LogSamplingFiltered(ILogger logger, double topP, double temperature);

    [LoggerMessage(
        EventId = 6002,
        Level = LogLevel.Warning,
        Message = "Clamped max_tokens from {Requested} to {Limit} for /v1/messages.")]
    private static partial void LogMaxTokensClamped(ILogger logger, double requested, double limit);

    private void LogPlanWarnings(CopilotMessagesPatchPlan plan)
    {
        if (_logger is null)
        {
            return;
        }

        if (plan.SamplingTemperature is { } temperature && plan.SamplingTopP is { } topP)
        {
            LogSamplingFiltered(_logger, topP, temperature);
        }

        if (plan.ClampedMaxTokensRequested is { } requested && plan.ClampedMaxTokensLimit is { } limit)
        {
            LogMaxTokensClamped(_logger, requested, limit);
        }
    }
}
