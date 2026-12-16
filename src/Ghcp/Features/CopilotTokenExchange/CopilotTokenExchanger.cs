using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.CopilotTokenExchange;

public static class CopilotTokenExchanger
{
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    public static bool IsTransientStatus(int statusCode) =>
        statusCode is 408 or 429 or 500 or 502 or 503 or 504 or 529;

    public static async Task<CopilotTokenLease> ExchangeAsync(
        Uri gitHubApiBaseUrl,
        string gitHubToken,
        CopilotAccountType accountType,
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        HttpClient client = httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(gitHubApiBaseUrl, "copilot_internal/v2/token"));
        CopilotHeaders.ApplyGitHubApi(request, gitHubToken);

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
                int statusCode = (int)response.StatusCode;
                throw new CopilotTokenExchangeException(
                    $"token exchange failed: HTTP {statusCode}",
                    statusCode,
                    IsTransientStatus(statusCode));
            }

            byte[] payload = await response.Content.ReadAsByteArrayAsync(timeout.Token);

            if (!TryReadToken(payload, out string token, out string? apiBase, out long expiresAtUnix, out int refreshIn))
            {
                throw new CopilotTokenExchangeException(
                    "token exchange failed: response does not carry a valid token");
            }

            Uri apiUri;
            if (!string.IsNullOrEmpty(apiBase))
            {
                if (!GhcpApiBaseUrl.TryCreate(apiBase, out Uri? parsedApiUri, out _))
                {
                    throw new CopilotTokenExchangeException(
                        "token exchange failed: endpoints.api must be an https URL unless the host is loopback");
                }

                apiUri = parsedApiUri!;
            }
            else
            {
                apiUri = CopilotAccountTypeDefaults.FallbackApiBase(accountType);
            }

            DateTimeOffset expiresAt = expiresAtUnix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(expiresAtUnix)
                : timeProvider.GetUtcNow() + TimeSpan.FromSeconds(refreshIn);

            return new CopilotTokenLease(new UpstreamBearer(apiUri, token, expiresAt), refreshIn);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CopilotTokenExchangeException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new CopilotTokenExchangeException("token exchange failed: response is not valid JSON", innerException: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new CopilotTokenExchangeException(
                timeout.IsCancellationRequested
                    ? "token exchange failed: GitHub API timed out"
                    : "token exchange failed: GitHub API unreachable",
                isTransient: true,
                innerException: ex);
        }
    }

    private static bool TryReadToken(
        byte[] payload,
        out string token,
        out string? apiBase,
        out long expiresAtUnix,
        out int refreshIn)
    {
        token = string.Empty;
        apiBase = null;
        expiresAtUnix = 0;
        refreshIn = 1500;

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
            else if (reader.ValueTextEquals("expires_at"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out expiresAtUnix))
                {
                    return false;
                }
            }
            else if (reader.ValueTextEquals("refresh_in"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out refreshIn) || refreshIn <= 0)
                {
                    return false;
                }
            }
            else if (reader.ValueTextEquals("endpoints"))
            {
                if (!reader.Read())
                {
                    return false;
                }

                if (reader.TokenType == JsonTokenType.Null)
                {
                    continue;
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return false;
                }

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("api"))
                    {
                        if (!reader.Read())
                        {
                            return false;
                        }

                        if (reader.TokenType == JsonTokenType.String)
                        {
                            string? raw = reader.GetString();
                            apiBase = string.IsNullOrWhiteSpace(raw) ? null : raw;
                        }
                        else if (reader.TokenType != JsonTokenType.Null)
                        {
                            return false;
                        }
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

        return token.Length > 0;
    }
}
