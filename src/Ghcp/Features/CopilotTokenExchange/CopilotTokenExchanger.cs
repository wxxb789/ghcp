using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.CopilotTokenExchange;

public static class CopilotTokenExchanger
{
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    public static async Task<CopilotUpstream> ExchangeAsync(
        GhcpRuntimeOptions options,
        IHttpClientFactory httpClientFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClientFactory);

        HttpClient client = httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(options.GitHubApiBaseUrl, "copilot_internal/v2/token"));
        CopilotHeaders.ApplyGitHubApi(request, options.GitHubToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ExchangeTimeout);

        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new CopilotTokenExchangeException(
                    $"token exchange failed: HTTP {(int)response.StatusCode}");
            }

            byte[] payload = await response.Content.ReadAsByteArrayAsync(timeout.Token);

            if (!TryReadToken(payload, out string? token, out string? apiBase))
            {
                throw new CopilotTokenExchangeException(
                    "token exchange failed: response does not carry token and endpoints.api");
            }

            if (!GhcpApiBaseUrl.TryCreate(apiBase, out Uri? apiUri, out _))
            {
                throw new CopilotTokenExchangeException(
                    "token exchange failed: endpoints.api must be an https URL unless the host is loopback");
            }

            return new CopilotUpstream(apiUri!, token!);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new CopilotTokenExchangeException("token exchange failed: response is not valid JSON");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new CopilotTokenExchangeException(
                timeout.IsCancellationRequested
                    ? "token exchange failed: GitHub API timed out"
                    : "token exchange failed: GitHub API unreachable");
        }
    }

    private static bool TryReadToken(byte[] payload, out string token, out string apiBase)
    {
        token = string.Empty;
        apiBase = string.Empty;

        var reader = new Utf8JsonReader(payload);

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("token"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    return false;
                }

                token = reader.GetString() ?? string.Empty;
            }
            else if (reader.ValueTextEquals("endpoints"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return false;
                }

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("api"))
                    {
                        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                        {
                            return false;
                        }

                        apiBase = reader.GetString() ?? string.Empty;
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return token.Length > 0 && apiBase.Length > 0;
    }
}
