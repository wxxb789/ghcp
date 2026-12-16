namespace Ghcp.Hosting;

public sealed partial class GhcpApplication
{
    public static string BuildUrl(string host, int port) => $"http://{host}:{port}";
}
