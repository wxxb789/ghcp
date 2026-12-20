using System.Net.Http;

namespace Ghcp.Features.Probe;

public sealed class Probe
{
    public HttpClient Create(IHttpClientFactory factory) => factory.CreateClient("copilot");
}
