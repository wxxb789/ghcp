using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonText;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.CopilotTokenExchange;

public static class CopilotTokenExchanger
{
    public const int MinimumRefreshInSeconds = 30;
    public const int MaximumRefreshInSeconds = 86_400;
    public static readonly TimeSpan MinimumExpiresIn = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumExpiresIn = TimeSpan.FromHours(24);

    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    private static bool IsTransientStatus(int statusCode) =>
        statusCode is 408 or 429 or 500 or 502 or 503 or 504 or 529;

    public static async Task<CopilotTokenLease> ExchangeAsync(
        Uri gitHubApiBaseUrl,
        string gitHubToken,
        CopilotAccountType accountType,
        string editorVersion,
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Action<string>? onClampWarning = null)
    {
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);
        ArgumentException.ThrowIfNullOrEmpty(editorVersion);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        HttpClient client = httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(gitHubApiBaseUrl, "copilot_internal/v2/token"));
        CopilotHeaders.ApplyGitHubApi(request, gitHubToken, editorVersion);

        using var timeoutCts = new CancellationTokenSource(ExchangeTimeout, timeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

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
                    isTransient: IsTransientStatus(statusCode));
            }

            byte[] payload = await response.Content.ReadAsByteArrayAsync(timeout.Token);

            TokenPayload? tokenPayload = TryReadToken(payload);
            if (tokenPayload is null)
            {
                throw new CopilotTokenExchangeException(
                    "token exchange failed: response does not carry a valid token");
            }

            Uri apiUri;
            if (!string.IsNullOrEmpty(tokenPayload.ApiBase))
            {
                if (!GhcpApiBaseUrl.TryCreate(tokenPayload.ApiBase, out Uri? parsedApiUri, out _))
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

            DateTimeOffset now = timeProvider.GetUtcNow();
            int refreshIn = ClampRefreshIn(tokenPayload.RefreshIn, onClampWarning);
            DateTimeOffset expiresAt = ClampExpiresAt(now, tokenPayload.ExpiresAtUnix, refreshIn, onClampWarning);

            return new CopilotTokenLease(new UpstreamBearer(apiUri, tokenPayload.Token, expiresAt), refreshIn);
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
                    : ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                        ? "token exchange failed: GitHub API TLS validation failed"
                        : "token exchange failed: GitHub API unreachable",
                isTransient: true,
                innerException: ex);
        }
    }

    private static int ClampRefreshIn(long? rawRefreshIn, Action<string>? onClampWarning)
    {
        if (rawRefreshIn is not long value)
        {
            return 1500;
        }

        if (value < MinimumRefreshInSeconds)
        {
            onClampWarning?.Invoke($"refresh_in {value}s is below floor; clamped to {MinimumRefreshInSeconds}s");
            return MinimumRefreshInSeconds;
        }

        if (value > MaximumRefreshInSeconds)
        {
            onClampWarning?.Invoke($"refresh_in {value}s exceeds ceiling; clamped to {MaximumRefreshInSeconds}s");
            return MaximumRefreshInSeconds;
        }

        return (int)value;
    }

    private static DateTimeOffset ClampExpiresAt(
        DateTimeOffset now,
        long? expiresAtUnix,
        int clampedRefreshIn,
        Action<string>? onClampWarning)
    {
        if (expiresAtUnix is not long rawExpiresAt)
        {
            return now + TimeSpan.FromSeconds(clampedRefreshIn);
        }

        DateTimeOffset floor = now + MinimumExpiresIn;
        DateTimeOffset ceiling = now + MaximumExpiresIn;
        long floorUnix = floor.ToUnixTimeSeconds();
        long ceilingUnix = ceiling.ToUnixTimeSeconds();

        if (rawExpiresAt < floorUnix)
        {
            onClampWarning?.Invoke($"expires_at {rawExpiresAt} is out of range (below floor); clamped to +{MinimumExpiresIn.TotalSeconds:0}s");
            return floor;
        }

        if (rawExpiresAt > ceilingUnix)
        {
            onClampWarning?.Invoke($"expires_at {rawExpiresAt} is out of range (above ceiling); clamped to +{MaximumExpiresIn.TotalSeconds:0}s");
            return ceiling;
        }

        return DateTimeOffset.FromUnixTimeSeconds(rawExpiresAt);
    }

    private sealed record TokenPayload(string Token, string? ApiBase, long? ExpiresAtUnix, long? RefreshIn);

    private static TokenPayload? TryReadToken(byte[] payload)
    {
        string token = string.Empty;
        string? apiBase = null;
        long? expiresAtUnix = null;
        long? refreshIn = null;

        var reader = new Utf8JsonReader(payload);

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!JsonText.TryNameEquals(ref reader, "token", out bool isToken)
                || !JsonText.TryNameEquals(ref reader, "expires_at", out bool isExpiresAt)
                || !JsonText.TryNameEquals(ref reader, "refresh_in", out bool isRefreshIn)
                || !JsonText.TryNameEquals(ref reader, "endpoints", out bool isEndpoints))
            {
                return null;
            }

            if (isToken)
            {
                if (!reader.Read() || !JsonText.TryReadString(ref reader, out token))
                {
                    return null;
                }
            }
            else if (isExpiresAt)
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !TryReadSaturatedInt64(ref reader, out long parsedExpiresAt))
                {
                    return null;
                }

                expiresAtUnix = parsedExpiresAt;
            }
            else if (isRefreshIn)
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !TryReadSaturatedInt64(ref reader, out long parsedRefreshIn))
                {
                    return null;
                }

                refreshIn = parsedRefreshIn;
            }
            else if (isEndpoints)
            {
                if (!reader.Read())
                {
                    return null;
                }

                if (reader.TokenType == JsonTokenType.Null)
                {
                    continue;
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return null;
                }

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (!JsonText.TryNameEquals(ref reader, "api", out bool isApi))
                    {
                        return null;
                    }

                    if (isApi)
                    {
                        if (!reader.Read())
                        {
                            return null;
                        }

                        if (reader.TokenType == JsonTokenType.String)
                        {
                            if (!JsonText.TryReadString(ref reader, out string raw))
                            {
                                return null;
                            }

                            apiBase = string.IsNullOrWhiteSpace(raw) ? null : raw;
                        }
                        else if (reader.TokenType != JsonTokenType.Null)
                        {
                            return null;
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

        return token.Length > 0 ? new TokenPayload(token, apiBase, expiresAtUnix, refreshIn) : null;
    }

    private static bool TryReadSaturatedInt64(ref Utf8JsonReader reader, out long value)
    {
        if (reader.TryGetInt64(out value))
        {
            return true;
        }

        if (reader.TryGetDouble(out double dbl) && !double.IsNaN(dbl))
        {
            if (dbl >= long.MaxValue)
            {
                value = long.MaxValue;
                return true;
            }

            if (dbl <= long.MinValue)
            {
                value = long.MinValue;
                return true;
            }

            value = (long)dbl;
            return true;
        }

        value = 0;
        return false;
    }
}
