using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static class RequestActivityLog
{
    public static void Emit(ILogger logger, string prompt)
    {
        logger.LogWarning("Prompt {prompt} was too long", prompt);
    }
}
