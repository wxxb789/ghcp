namespace Ghcp.MockUpstream;

public static class MockCredentials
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
