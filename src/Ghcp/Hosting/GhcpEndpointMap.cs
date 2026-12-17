using Ghcp.Features.ChatCompletions;
using Ghcp.Features.Health;
using Ghcp.Features.ModelsList;
using Ghcp.Features.TokenStatus;
using Ghcp.Features.UsageStatus;

namespace Ghcp.Hosting;

public static class GhcpEndpointMap
{
    public static void Map(WebApplication app)
    {
        ChatCompletionsEndpoint.Map(app);
        ModelsListEndpoint.Map(app);
        HealthEndpoint.Map(app);
        TokenStatusEndpoint.Map(app);
        UsageStatusEndpoint.Map(app);
    }
}
