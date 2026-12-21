using System.Net.Http;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static object Validator => HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
}
