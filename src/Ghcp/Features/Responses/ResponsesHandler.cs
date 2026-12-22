using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.Responses;

public sealed class ResponsesHandler(GenerativePipelineRunner runner)
{
    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
    }
}
