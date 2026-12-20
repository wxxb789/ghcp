namespace Ghcp.Features.UpstreamDispatch;

internal static class CopilotHttpClientSetup
{
    internal const string ClientName = "copilot";
    internal static SocketsHttpHandler CreateHandler() => new();
}
