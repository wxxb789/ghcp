#if GHCP_E2E_SEAMS
using System.Text.Json;

namespace Ghcp.Platform;

/// <summary>
/// ui-e2e only: serves a canonical M365 gateway catalog for the three built-in endpoints so the
/// browser proof can register the M365 target hermetically. Compiled out of release builds (the
/// `GhcpE2eSeams` MSBuild property defines <c>GHCP_E2E_SEAMS</c>; the published release never sets it)
/// and inert unless the fake M365 broker switch is on. Every other request passes through.
/// </summary>
internal sealed class E2eM365CatalogHandler : DelegatingHandler
{
    internal const string SwitchVariable = "GHCP_E2E_M365_FAKE";

    internal const string CatalogJson =
        """{"data":[{"id":"claude-opus-5.5","name":"Claude Opus 5.5","publisher":"Anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"limits":{"max_context_window_tokens":1000000}}},{"id":"gpt-5.2","name":"GPT-5.2","publisher":"OpenAI","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["low","high"]}}}]}""";

    private readonly bool enabled;

    public E2eM365CatalogHandler(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        enabled = string.Equals(environment.GetVariable(SwitchVariable), "1", StringComparison.Ordinal);
    }

    internal static bool IsM365Host(string host) =>
        host is "loki.delve.office.com" or "df.loki.delve.office.com" or "msit.loki.delve.office.com";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (enabled
            && request.Method == HttpMethod.Get
            && request.RequestUri is { } uri
            && IsM365Host(uri.Host))
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(CatalogJson, System.Text.Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
#endif
