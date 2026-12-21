namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";
    internal const string InternalClientName = "internal-copilot";
    internal static SocketsHttpHandler CreateHandler() => new();
}
