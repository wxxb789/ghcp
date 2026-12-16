namespace Ghcp.Features.Health;

public static class HealthEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/", static () => Results.Text("Server running", "text/plain"));
        endpoints.MapGet("/health", static (HttpContext context, HealthHandler handler) => handler.HandleAsync(context));
    }
}
