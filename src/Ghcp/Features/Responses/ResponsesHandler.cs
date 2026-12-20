using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.Responses;

public sealed class ResponsesHandler(GenerativePipelineRunner runner)
{
    public Task HandleAsync(HttpContext context) =>
        runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, context.RequestAborted);
}
