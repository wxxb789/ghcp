using System.Net.Http;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static object? Callback = new HttpClientHandler().ServerCertificateCustomValidationCallback;
}
