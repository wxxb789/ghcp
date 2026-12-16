using System.Net;
using System.Net.Http.Headers;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.UpstreamCredentials;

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
        IUpstreamBearerSource bearerSource,
        string relativePath,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bearerSource);

        UpstreamBearer bearer = await bearerSource.GetBearerAsync(cancellationToken);
        HttpResponseMessage response = await SendOnceAsync(bearer, relativePath, body, cancellationToken);

        if (response.StatusCode != HttpStatusCode.Unauthorized || cancellationToken.IsCancellationRequested)
        {
            return response;
        }

        UpstreamBearer? refreshed;
        try
        {
            refreshed = await bearerSource.RefreshAfterUnauthorizedAsync(cancellationToken);
        }
        catch
        {
            response.Dispose();
            throw;
        }

        if (refreshed is null)
        {
            return response;
        }

        response.Dispose();
        return await SendOnceAsync(refreshed, relativePath, body, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        UpstreamBearer bearer,
        string relativePath,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        var content = new ReadOnlyMemoryContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(bearer.ApiBase, relativePath))
        {
            Content = content,
        };

        CopilotHttpVersion.Apply(request);
        CopilotHeaders.Apply(request, bearer.Token);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.ClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
