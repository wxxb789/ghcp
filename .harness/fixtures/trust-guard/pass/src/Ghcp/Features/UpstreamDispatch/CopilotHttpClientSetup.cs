using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public static IServiceCollection Add(IServiceCollection services)
    {
        services.AddHttpClient("copilot", _ => { });
        using var handler = new SocketsHttpHandler();
        return services;
    }
}
