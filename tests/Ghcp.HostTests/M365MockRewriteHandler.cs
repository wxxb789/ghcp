namespace Ghcp.HostTests;

/// <summary>Routes M365 gateway endpoint paths to the in-process mock's existing Copilot paths.</summary>
internal sealed class M365MockRewriteHandler : DelegatingHandler
{
    private const string BasePath = "/api/v1/llmapi";

    public M365MockRewriteHandler(HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        string path = uri.AbsolutePath;
        if (path.StartsWith(BasePath + "/", StringComparison.Ordinal))
        {
            string relative = path[(BasePath.Length + 1)..];
            string mapped = relative switch
            {
                "models" => "/models",
                "v1/messages" => "/v1/messages",
                "responses" => "/responses",
                _ => "/" + relative,
            };
            request.RequestUri = new Uri($"https://{HostFixture.CopilotApiHost}{mapped}{uri.Query}");
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Ghcp.MockUpstream.MockCredentials.CopilotBearer);
            request.Headers.Remove("copilot-integration-id");
            request.Headers.TryAddWithoutValidation(
                "copilot-integration-id", Ghcp.MockUpstream.MockCredentials.IntegrationId);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
