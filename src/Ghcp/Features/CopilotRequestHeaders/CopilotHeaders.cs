using System.Net.Http.Headers;

namespace Ghcp.Features.CopilotRequestHeaders;

public static class CopilotHeaders
{
    private const string CopilotVersion = "0.26.7";
    private const string EditorPluginVersion = "copilot-chat/" + CopilotVersion;
    private const string UserAgent = "GitHubCopilotChat/" + CopilotVersion;
    private const string ApiVersion = "2025-04-01";

    // Mirrors ghc-proxy v0.12.5 src/clients/api-config.ts copilotHeaders (read 2026-12-16).
    // Copilot-side shaping and its dated probe land with Goal 0005.
    public static void Apply(HttpRequestMessage request, string bearerToken)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("Authorization", "Bearer " + bearerToken);
        headers.TryAddWithoutValidation("copilot-integration-id", "vscode-chat");
        ApplyClientIdentity(headers);
        headers.TryAddWithoutValidation("openai-intent", "conversation-panel");
        headers.TryAddWithoutValidation("x-request-id", Guid.NewGuid().ToString());
    }

    public static void ApplyGitHubApi(HttpRequestMessage request, string githubToken)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("accept", "application/json");
        headers.TryAddWithoutValidation("authorization", "token " + githubToken);
        ApplyClientIdentity(headers);
    }

    public static void ApplyGitHubStandard(HttpRequestMessage request)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("accept", "application/json");
    }

    public static void ApplyGitHubUserApi(HttpRequestMessage request, string githubToken)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("accept", "application/json");
        headers.TryAddWithoutValidation("authorization", "token " + githubToken);
        headers.TryAddWithoutValidation("user-agent", UserAgent);
    }

    private static void ApplyClientIdentity(HttpRequestHeaders headers)
    {
        headers.TryAddWithoutValidation("editor-version", "vscode/unknown");
        headers.TryAddWithoutValidation("editor-plugin-version", EditorPluginVersion);
        headers.TryAddWithoutValidation("user-agent", UserAgent);
        headers.TryAddWithoutValidation("x-github-api-version", ApiVersion);
        headers.TryAddWithoutValidation("x-vscode-user-agent-library-version", "electron-fetch");
    }
}
