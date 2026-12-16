using Ghcp.Features.OpenAiChatProtocol;

namespace Ghcp.Features.GenerativePipeline;

public static class GenerativePipelineRunner
{
    public const string Name = "generative";

    public static string Decoder() => OpenAiChatProtocolRequestDecoder.Name;
}
