using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static void Add(IServiceCollection services) => services.AddHttpClient("probe");
}
