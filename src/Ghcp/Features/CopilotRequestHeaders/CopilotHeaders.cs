using System.Net.Http.Headers;

namespace Ghcp.Features.CopilotRequestHeaders;

public static class CopilotHeaders
{
    /// <summary>ghc-proxy's constant when neither the remote nor the local probe yields a version.</summary>
    public const string FallbackEditorVersion = "1.104.3";

    private const string CopilotVersion = "0.26.7";
    private const string EditorPluginVersion = "copilot-chat/" + CopilotVersion;
    private const string UserAgent = "GitHubCopilotChat/" + CopilotVersion;
    private const string ApiVersion = "2025-04-01";

    // Mirrors ghc-proxy v0.12.5 src/clients/api-config.ts copilotHeaders (read 2026-12-16).
    // Copilot-side shaping and its dated probe land with Goal 0005.
    public static void Apply(
        HttpRequestMessage request,
        string bearerToken,
        string editorVersion,
        string requestId,
        string? apiVersion = null,
        IReadOnlyDictionary<string, string>? requestHeaders = null)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("Authorization", "Bearer " + bearerToken);
        headers.TryAddWithoutValidation("copilot-integration-id", "vscode-chat");
        ApplyClientIdentity(headers, editorVersion, apiVersion);
        headers.TryAddWithoutValidation("openai-intent", "conversation-panel");
        headers.TryAddWithoutValidation("x-request-id", requestId);
        if (requestHeaders is not null)
        {
            foreach ((string name, string value) in requestHeaders)
            {
                headers.Remove(name);
                headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    public static void ApplyGitHubApi(HttpRequestMessage request, string githubToken, string editorVersion)
    {
        ApplyGitHubStandard(request);
        request.Headers.TryAddWithoutValidation("authorization", "token " + githubToken);
        ApplyClientIdentity(request.Headers, editorVersion);
    }

    public static void ApplyGitHubStandard(HttpRequestMessage request)
    {
        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("accept", "application/json");
    }

    public static void ApplyGitHubUserApi(HttpRequestMessage request, string githubToken)
    {
        ApplyGitHubStandard(request);
        request.Headers.TryAddWithoutValidation("authorization", "token " + githubToken);
        request.Headers.TryAddWithoutValidation("user-agent", UserAgent);
    }

    private static void ApplyClientIdentity(
        HttpRequestHeaders headers,
        string editorVersion,
        string? apiVersion = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(editorVersion);

        headers.TryAddWithoutValidation("editor-version", "vscode/" + editorVersion);
        headers.TryAddWithoutValidation("editor-plugin-version", EditorPluginVersion);
        headers.TryAddWithoutValidation("user-agent", UserAgent);
        headers.TryAddWithoutValidation("x-github-api-version", apiVersion ?? ApiVersion);
        headers.TryAddWithoutValidation("x-vscode-user-agent-library-version", "electron-fetch");
    }
}
