using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.CopilotTokenExchange;

public static class CopilotTokenExchanger
{
    public const int MinimumRefreshInSeconds = 30;
    public const int MaximumRefreshInSeconds = 86_400;
    public static readonly TimeSpan MinimumExpiresIn = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumExpiresIn = TimeSpan.FromHours(24);

    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    public static bool IsTransientStatus(int statusCode) =>
        statusCode is 408 or 429 or 500 or 502 or 503 or 504 or 529;

    public static async Task<CopilotTokenLease> ExchangeAsync(
        Uri gitHubApiBaseUrl,
        string gitHubToken,
        CopilotAccountType accountType,
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Action<string>? onClampWarning = null)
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

            if (!TryReadToken(
                    payload,
                    out string token,
                    out string? apiBase,
                    out bool hasExpiresAt,
                    out long expiresAtUnix,
                    out bool hasRefreshIn,
                    out long rawRefreshIn))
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

            DateTimeOffset now = timeProvider.GetUtcNow();
            int refreshIn = ClampRefreshIn(hasRefreshIn, rawRefreshIn, onClampWarning);
            DateTimeOffset expiresAt = ClampExpiresAt(now, hasExpiresAt, expiresAtUnix, refreshIn, onClampWarning);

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

    private static int ClampRefreshIn(bool hasRefreshIn, long rawRefreshIn, Action<string>? onClampWarning)
    {
        if (!hasRefreshIn)
        {
            return 1500;
        }

        if (rawRefreshIn < MinimumRefreshInSeconds)
        {
            onClampWarning?.Invoke($"refresh_in {rawRefreshIn}s is below floor; clamped to {MinimumRefreshInSeconds}s");
            return MinimumRefreshInSeconds;
        }

        if (rawRefreshIn > MaximumRefreshInSeconds)
        {
            onClampWarning?.Invoke($"refresh_in {rawRefreshIn}s exceeds ceiling; clamped to {MaximumRefreshInSeconds}s");
            return MaximumRefreshInSeconds;
        }

        return (int)rawRefreshIn;
    }

    private static DateTimeOffset ClampExpiresAt(
        DateTimeOffset now,
        bool hasExpiresAt,
        long expiresAtUnix,
        int clampedRefreshIn,
        Action<string>? onClampWarning)
    {
        if (!hasExpiresAt)
        {
            return now + TimeSpan.FromSeconds(clampedRefreshIn);
        }

        DateTimeOffset floor = now + MinimumExpiresIn;
        DateTimeOffset ceiling = now + MaximumExpiresIn;
        long floorUnix = floor.ToUnixTimeSeconds();
        long ceilingUnix = ceiling.ToUnixTimeSeconds();

        if (expiresAtUnix < floorUnix)
        {
            onClampWarning?.Invoke($"expires_at {expiresAtUnix} is out of range (below floor); clamped to +{MinimumExpiresIn.TotalSeconds:0}s");
            return floor;
        }

        if (expiresAtUnix > ceilingUnix)
        {
            onClampWarning?.Invoke($"expires_at {expiresAtUnix} is out of range (above ceiling); clamped to +{MaximumExpiresIn.TotalSeconds:0}s");
            return ceiling;
        }

        return DateTimeOffset.FromUnixTimeSeconds(expiresAtUnix);
    }

    private static bool TryReadToken(
        byte[] payload,
        out string token,
        out string? apiBase,
        out bool hasExpiresAt,
        out long expiresAtUnix,
        out bool hasRefreshIn,
        out long refreshIn)
    {
        token = string.Empty;
        apiBase = null;
        hasExpiresAt = false;
        expiresAtUnix = 0;
        hasRefreshIn = false;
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
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !TryReadSaturatedInt64(ref reader, out expiresAtUnix))
                {
                    return false;
                }

                hasExpiresAt = true;
            }
            else if (reader.ValueTextEquals("refresh_in"))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !TryReadSaturatedInt64(ref reader, out refreshIn))
                {
                    return false;
                }

                hasRefreshIn = true;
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
