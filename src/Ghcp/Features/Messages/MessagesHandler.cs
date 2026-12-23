using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.Messages;

public sealed class MessagesHandler(GenerativePipelineRunner runner)
{
    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            await runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
    }
}
