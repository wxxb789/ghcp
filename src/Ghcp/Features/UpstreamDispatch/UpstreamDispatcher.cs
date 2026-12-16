using System.Net.Http.Headers;
using Ghcp.Features.CopilotRequestHeaders;

namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamDispatcher
{
    private readonly IHttpClientFactory _httpClientFactory;

    public UpstreamDispatcher(IHttpClientFactory httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _httpClientFactory = httpClientFactory;
    }

    public async Task<HttpResponseMessage> PostAsync(
        CopilotUpstream upstream,
        string relativePath,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        var content = new ReadOnlyMemoryContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(upstream.ApiBase, relativePath))
        {
            Content = content,
        };

        CopilotHttpVersion.Apply(request);
        CopilotHeaders.Apply(request, upstream.BearerToken);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.ClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
