namespace Ghcp.MockUpstream;

/// <summary>
/// The credential contract the mock enforces, so a proxy that stops sending the Copilot/GitHub headers
/// fails its tests instead of passing them.
/// </summary>
public static class MockExpectations
{
    public const string GitHubToken = "mock-github-token";

    public const string CopilotBearer = "mock-copilot-token-0001";

    public const string IntegrationId = "vscode-chat";

    public static bool AcceptsGitHubToken(HttpRequest request) =>
        string.Equals(request.Headers.Authorization.ToString(), "token " + GitHubToken, StringComparison.Ordinal);

    public static bool AcceptsCopilotRequest(HttpRequest request) =>
        string.Equals(request.Headers.Authorization.ToString(), "Bearer " + CopilotBearer, StringComparison.Ordinal)
        && string.Equals(request.Headers["copilot-integration-id"].ToString(), IntegrationId, StringComparison.Ordinal);
}
