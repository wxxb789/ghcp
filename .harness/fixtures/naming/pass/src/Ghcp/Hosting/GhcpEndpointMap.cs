using Ghcp.Features.Thing;

namespace Ghcp.Hosting;

public static class GhcpEndpointMap
{
    public static void Map(WebApplication app)
    {
        ThingEndpoint.Map(app);
    }
}
