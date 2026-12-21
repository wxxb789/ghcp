using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler(GenerativePipelineRunner runner)
{
    public Task HandleAsync(HttpContext context) =>
        runner.ExecuteAsync(context, ClientProtocol.OpenAiChat, context.RequestAborted);
}
