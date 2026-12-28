using System.Net.Http.Headers;

namespace Ghcp.Features.CopilotRequestHeaders;

/// <summary>
/// The Microsoft 365 Copilot gateway header contract. It mirrors what the Copilot host sends for a
/// user-initiated turn and never carries Copilot/GitHub identity headers.
/// </summary>
public static class M365Headers
{
    public const string AnthropicVersion = "2023-06-01";
    public const string ApiVersion = "2026-10-16";

    public static void Apply(
        HttpRequestMessage request,
        string bearerToken,
        IReadOnlyDictionary<string, string>? overlayHeaders = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(bearerToken);

        HttpRequestHeaders headers = request.Headers;
        headers.TryAddWithoutValidation("Authorization", "Bearer " + bearerToken);
        if (request.Content is null)
        {
            // Bodyless requests omit content-type without attaching empty content.
        }
        else
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
        headers.TryAddWithoutValidation("X-ClientType", "Copilot");
        headers.TryAddWithoutValidation("X-ClientFeature", "LlmApiProxy");
        headers.TryAddWithoutValidation("X-ClientScenario", "Code");
        headers.TryAddWithoutValidation("X-HostPlatform", "Windows");
        headers.TryAddWithoutValidation("X-Llm-Api-Version", ApiVersion);
        headers.TryAddWithoutValidation("X-ConversationId", Guid.NewGuid().ToString());
        headers.TryAddWithoutValidation("X-ClientCallId", Guid.NewGuid().ToString());
        headers.TryAddWithoutValidation("X-Initiator", "user");

        if (overlayHeaders is null)
        {
            return;
        }

        foreach ((string name, string value) in overlayHeaders)
        {
            if (!string.Equals(name, "anthropic-beta", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            headers.Remove(name);
            headers.TryAddWithoutValidation(name, value);
        }
    }
}
