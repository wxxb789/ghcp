namespace Ghcp.Features.Thing;

public static class ThingEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/thing", static () => "thing");
    }
}
