using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler(GenerativePipelineRunner runner)
{
    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            await runner.ExecuteAsync(context, ClientProtocol.OpenAiChat, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
    }
}
