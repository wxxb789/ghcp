using Ghcp.Features.ChatCompletions;

namespace Ghcp.Hosting;

public static class GhcpEndpointMap
{
    public static void Map(WebApplication app)
    {
        ChatCompletionsEndpoint.Map(app);
    }
}
