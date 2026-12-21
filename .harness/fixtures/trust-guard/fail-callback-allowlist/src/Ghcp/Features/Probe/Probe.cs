using System.Net.Security;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static object? Callback = typeof(RemoteCertificateValidationCallback);
}
