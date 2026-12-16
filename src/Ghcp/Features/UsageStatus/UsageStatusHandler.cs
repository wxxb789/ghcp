using System.Text;
using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelsList;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.UsageStatus;

/// <summary>
/// ghc-proxy usage/handler.ts: GET {githubApiBaseUrl}/copilot_internal/user with the GitHub headers.
/// A 2xx body is relayed byte for byte after a JSON validity check (delta usage-json-lexemes);
/// upstream failures take the shared envelope with retry-after.
/// </summary>
public sealed class UsageStatusHandler
{
    private readonly UpstreamDispatcher _dispatcher;
    private readonly Uri _gitHubApiBaseUrl;
    private readonly string _gitHubToken;

    public UsageStatusHandler(GhcpRuntimeOptions options, UpstreamDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        _gitHubApiBaseUrl = options.GitHubApiBaseUrl;
        _gitHubToken = options.GitHubToken;
    }

    public async Task HandleAsync(HttpContext context)
    {
        CancellationToken cancellationToken = context.RequestAborted;
        HttpResponseMessage response;
        try
        {
            response = await _dispatcher.GetGitHubAsync(
                _gitHubApiBaseUrl,
                "copilot_internal/user",
                _gitHubToken,
                cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            await ModelsListProjection.WriteErrorAsync(context, 500, ex.Message, "error", retryAfter: null);
            return;
        }

        using (response)
        {
            await HandleResponseAsync(context, response, cancellationToken);
        }
    }

    private static async Task HandleResponseAsync(
        HttpContext context,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {

        if (!response.IsSuccessStatusCode)
        {
            UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
                "Failed to get usage",
                response,
                cancellationToken);
            await ModelsListProjection.WriteBodyAsync(
                context,
                failure.StatusCode,
                Encoding.UTF8.GetBytes(failure.Body),
                failure.RetryAfter);
            return;
        }

        byte[] body;
        try
        {
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            await ModelsListProjection.WriteErrorAsync(context, 500, ex.Message, "error", retryAfter: null);
            return;
        }

        if (!IsValidJson(body))
        {
            await ModelsListProjection.WriteErrorAsync(
                context,
                500,
                "the usage response is not valid JSON",
                "error",
                retryAfter: null);
            return;
        }

        string contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = contentType;
        await context.Response.Body.WriteAsync(body, cancellationToken);
    }

    private static bool IsValidJson(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
