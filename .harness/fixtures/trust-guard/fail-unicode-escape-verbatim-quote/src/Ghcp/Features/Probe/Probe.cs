using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

public static class Probe
{
    private const string Quote = @"""";

    public static string Text(string value) => $@"""{value}""";

    public static string Describe() => Quote + Text(nameof(Probe)) + typeof(X509\u0053tore).Name;
}
