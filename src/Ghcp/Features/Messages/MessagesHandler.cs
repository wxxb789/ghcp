using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.Messages;

public sealed class MessagesHandler(GenerativePipelineRunner runner)
{
    public Task HandleAsync(HttpContext context) =>
        runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, context.RequestAborted);
}
