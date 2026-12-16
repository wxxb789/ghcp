namespace Ghcp.MockUpstream;

public static class MockCredentials
{
    public const string GitHubToken = "mock-github-token";

    public const string DeviceFlowGitHubToken = "ghu_FAKE_device_flow_0001";

    public const string DeviceClientId = "Iv1.b507a08c87ecfe98";

    public const string DeviceGrantType = "urn:ietf:params:oauth:grant-type:device_code";

    public const string ExpectedDeviceCode = "mock-device-code-0001";

    public const string ExpectedUserCode = "FAKE-0001";

    public const string MockUserLogin = "mock-user";

    public const string CopilotBearer = "mock-copilot-token-0001";

    public const string IntegrationId = "vscode-chat";

    public static string FormatCopilotBearer(int sequence) => $"mock-copilot-token-{sequence:D4}";

    public static bool AcceptsGitHubToken(HttpRequest request) =>
        string.Equals(request.Headers.Authorization.ToString(), "token " + GitHubToken, StringComparison.Ordinal)
        || string.Equals(request.Headers.Authorization.ToString(), "token " + DeviceFlowGitHubToken, StringComparison.Ordinal);

    public static bool AcceptsCopilotRequest(HttpRequest request) =>
        AcceptsCopilotRequest(request, CopilotBearer);

    public static bool AcceptsCopilotRequest(HttpRequest request, Func<string, bool> isTokenActive)
    {
        if (!string.Equals(request.Headers["copilot-integration-id"].ToString(), IntegrationId, StringComparison.Ordinal))
        {
            return false;
        }

        string auth = request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return false;
        }

        return isTokenActive(auth["Bearer ".Length..]);
    }

    public static bool AcceptsCopilotRequest(HttpRequest request, string expectedBearer) =>
        AcceptsCopilotRequest(request, token => string.Equals(token, expectedBearer, StringComparison.Ordinal));
}
