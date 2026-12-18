using System.Net;
using System.Net.Http.Headers;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamDispatcher
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _editorVersion;

    public UpstreamDispatcher(IHttpClientFactory httpClientFactory, string editorVersion)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentException.ThrowIfNullOrEmpty(editorVersion);
        _httpClientFactory = httpClientFactory;
        _editorVersion = editorVersion;
    }

    public Task<HttpResponseMessage> PostAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null) =>
        SendWithReplayAsync(bearerSource, relativePath, body, apiVersion: null, headers, cancellationToken);

    /// <summary>Copilot GET (the model catalog): same bearer, same single 401 replay, optional API version.</summary>
    public Task<HttpResponseMessage> GetAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        string? apiVersion,
        CancellationToken cancellationToken) =>
        SendWithReplayAsync(bearerSource, relativePath, body: null, apiVersion, headers: null, cancellationToken);

    private async Task<HttpResponseMessage> SendWithReplayAsync(
        IUpstreamBearerSource bearerSource,
        string relativePath,
        ReadOnlyMemory<byte>? body,
        string? apiVersion,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bearerSource);

        UpstreamBearer bearer = await bearerSource.GetBearerAsync(cancellationToken);
        HttpResponseMessage response = await SendOnceAsync(bearer, relativePath, body, apiVersion, headers, cancellationToken);

        return await ReplayOnceAsync(bearerSource, response, cancellationToken)
            ? await SendOnceAsync(
                await bearerSource.GetBearerAsync(cancellationToken),
                relativePath,
                body,
                apiVersion,
                headers,
                cancellationToken)
            : response;
    }

    /// <summary>GitHub GET with the GitHub header profile (no Copilot bearer, no replay).</summary>
    public async Task<HttpResponseMessage> GetGitHubAsync(
        Uri gitHubApiBaseUrl,
        string relativePath,
        string gitHubToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gitHubApiBaseUrl, relativePath));
        CopilotHeaders.ApplyGitHubApi(request, gitHubToken, _editorVersion);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async Task<bool> ReplayOnceAsync(
        IUpstreamBearerSource bearerSource,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode != HttpStatusCode.Unauthorized || cancellationToken.IsCancellationRequested)
        {
            return false;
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
            return false;
        }

        response.Dispose();
        return true;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        UpstreamBearer bearer,
        string relativePath,
        ReadOnlyMemory<byte>? body,
        string? apiVersion,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            body is null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(bearer.ApiBase, relativePath));

        if (body is { } content)
        {
            var requestContent = new ReadOnlyMemoryContent(content);
            requestContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content = requestContent;
        }

        CopilotHttpVersion.Apply(request);
        CopilotHeaders.Apply(request, bearer.Token, _editorVersion, apiVersion, headers);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.ClientName);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
