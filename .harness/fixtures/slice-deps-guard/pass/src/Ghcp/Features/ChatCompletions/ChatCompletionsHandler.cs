using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    public static string Run() => GenerativePipelineRunner.Name;

    public static string DescribeDispatch() => UpstreamDispatchers.Latest;
}
