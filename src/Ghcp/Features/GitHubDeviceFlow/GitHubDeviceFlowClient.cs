using System.Buffers;
using System.Net.Http.Headers;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonText;
using Ghcp.Platform;

namespace Ghcp.Features.GitHubDeviceFlow;

public sealed partial class GitHubDeviceFlowClient
{
    public const string ClientId = "Iv1.b507a08c87ecfe98";
    public const string Scope = "read:user";
    public const string DeviceGrantType = "urn:ietf:params:oauth:grant-type:device_code";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxPollRequestTimeout = TimeSpan.FromSeconds(30);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IExternalProcessLauncher _processLauncher;
    private readonly ILogger<GitHubDeviceFlowClient> _logger;

    public GitHubDeviceFlowClient(
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        IExternalProcessLauncher processLauncher,
        ILogger<GitHubDeviceFlowClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(processLauncher);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClientFactory = httpClientFactory;
        _timeProvider = timeProvider;
        _processLauncher = processLauncher;
        _logger = logger;
    }

    public async Task<DeviceCodeGrant> RequestDeviceCodeAsync(
        Uri githubBaseUrl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(githubBaseUrl);

        byte[] payload = BuildDeviceCodeRequestBody();
        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(githubBaseUrl, "login/device/code"))
        {
            Content = CreateJsonContent(payload),
        };
        CopilotHeaders.ApplyGitHubStandard(request);

        using TimeoutScope timeout = CreateTimeoutScope(RequestTimeout, cancellationToken);

        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new GitHubDeviceFlowException(
                    $"Failed to get device code: HTTP {(int)response.StatusCode}",
                    (int)response.StatusCode);
            }

            byte[] body = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (!TryParseDeviceCode(body, out DeviceCodeGrant? grant))
            {
                throw new GitHubDeviceFlowException(
                    "Failed to get device code: response is missing required fields.");
            }

            LogDeviceCodeCreated(_logger, grant!.ExpiresInSeconds, grant.IntervalSeconds);
            return grant;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (GitHubDeviceFlowException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new GitHubDeviceFlowException("Failed to get device code: response is not valid JSON.", innerException: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new GitHubDeviceFlowException(
                timeout.IsCancellationRequested
                    ? "Failed to get device code: request timed out."
                    : "Failed to get device code: GitHub unreachable.",
                innerException: ex);
        }
    }

    public async Task<string> PollAccessTokenAsync(
        Uri githubBaseUrl,
        DeviceCodeGrant grant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(githubBaseUrl);
        ArgumentNullException.ThrowIfNull(grant);

        DateTimeOffset deadline = _timeProvider.GetUtcNow() + TimeSpan.FromSeconds(grant.ExpiresInSeconds);
        int intervalSeconds = Math.Max(0, grant.IntervalSeconds) + 1;
        byte[] payload = BuildAccessTokenPollBody(grant.DeviceCode);
        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset pollStartedAt = _timeProvider.GetUtcNow();
            if (pollStartedAt >= deadline)
            {
                throw new GitHubDeviceFlowException("Device authorization failed: expired_token (device code expired).");
            }

            TimeSpan remainingBeforePoll = deadline - pollStartedAt;
            TimeSpan pollTimeout = ComputePollRequestTimeout(intervalSeconds, remainingBeforePoll);
            using TimeoutScope requestTimeout = CreateTimeoutScope(pollTimeout, cancellationToken);

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(githubBaseUrl, "login/oauth/access_token"))
            {
                Content = CreateJsonContent(payload),
            };
            CopilotHeaders.ApplyGitHubStandard(request);

            HttpResponseMessage? response = null;
            bool retryTransient = false;

            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestTimeout.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                LogPollTransientTransport(_logger, ex.GetType().Name, intervalSeconds);
                retryTransient = true;
            }

            if (!retryTransient && response is not null)
            {
                using (response)
                {
                    int statusCode = (int)response.StatusCode;
                    if (statusCode >= 500)
                    {
                        LogPollTransientHttp(_logger, statusCode, intervalSeconds);
                    }
                    else if (!response.IsSuccessStatusCode)
                    {
                        throw new GitHubDeviceFlowException(
                            $"Device authorization poll failed: HTTP {statusCode}.",
                            statusCode);
                    }
                    else
                    {
                        byte[] body;
                        try
                        {
                            body = await response.Content.ReadAsByteArrayAsync(requestTimeout.Token);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
                        {
                            LogPollTransientTransport(_logger, ex.GetType().Name, intervalSeconds);
                            body = [];
                            retryTransient = true;
                        }

                        if (retryTransient)
                        {
                            goto ScheduleNextPoll;
                        }

                        PollParseResult parsed = ParsePollBody(body);

                        if (parsed.Malformed)
                        {
                            throw new GitHubDeviceFlowException(
                                "Device authorization failed: malformed response from GitHub.");
                        }

                        if (!string.IsNullOrEmpty(parsed.AccessToken))
                        {
                            return parsed.AccessToken;
                        }

                        if (string.Equals(parsed.Error, "authorization_pending", StringComparison.Ordinal))
                        {
                            LogPollContinuing(_logger, "authorization_pending", intervalSeconds);
                        }
                        else if (string.Equals(parsed.Error, "slow_down", StringComparison.Ordinal))
                        {
                            intervalSeconds += 5;
                            LogPollContinuing(_logger, "slow_down", intervalSeconds);
                        }
                        else
                        {
                            string errorCode = string.IsNullOrEmpty(parsed.Error) ? "unknown_error" : parsed.Error;
                            throw new GitHubDeviceFlowException($"Device authorization failed: {errorCode}.");
                        }
                    }
                }
            }

        ScheduleNextPoll:
            DateTimeOffset now = _timeProvider.GetUtcNow();
            if (now >= deadline)
            {
                throw new GitHubDeviceFlowException("Device authorization failed: expired_token (device code expired).");
            }

            TimeSpan wait = TimeSpan.FromSeconds(intervalSeconds);
            if (now + wait >= deadline)
            {
                TimeSpan remaining = deadline - now;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, _timeProvider, cancellationToken);
                }

                throw new GitHubDeviceFlowException("Device authorization failed: expired_token (device code expired).");
            }

            await Task.Delay(wait, _timeProvider, cancellationToken);
        }
    }

    public async Task<GitHubUserIdentity> GetUserAsync(
        Uri githubApiBaseUrl,
        string githubToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(githubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(githubToken);

        HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.GitHubClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(githubApiBaseUrl, "user"));
        CopilotHeaders.ApplyGitHubUserApi(request, githubToken);

        using TimeoutScope timeout = CreateTimeoutScope(RequestTimeout, cancellationToken);

        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new GitHubDeviceFlowException(
                    $"Failed to verify GitHub user: HTTP {(int)response.StatusCode}",
                    (int)response.StatusCode);
            }

            byte[] body = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (!TryParseUserLogin(body, out string login))
            {
                throw new GitHubDeviceFlowException("Failed to verify GitHub user: response does not contain login.");
            }

            LogIdentityVerified(_logger, login);
            return new GitHubUserIdentity(login);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (GitHubDeviceFlowException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new GitHubDeviceFlowException("Failed to verify GitHub user: response is not valid JSON.", innerException: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new GitHubDeviceFlowException(
                timeout.IsCancellationRequested
                    ? "Failed to verify GitHub user: request timed out."
                    : "Failed to verify GitHub user: GitHub API unreachable.",
                innerException: ex);
        }
    }

    public async Task<(string GitHubToken, GitHubUserIdentity Identity)> AuthorizeAsync(
        Uri githubBaseUrl,
        Uri githubApiBaseUrl,
        bool openBrowser,
        bool showToken,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        DeviceCodeGrant grant = await RequestDeviceCodeAsync(githubBaseUrl, cancellationToken);
        consoleOut.WriteLine($"Please enter the code \"{grant.UserCode}\" in {grant.VerificationUri}");

        if (openBrowser)
        {
            try
            {
                _processLauncher.OpenUrl(grant.VerificationUri);
            }
            catch (Exception ex)
            {
                consoleError.WriteLine($"ghcp: could not open browser ({ex.Message}); open {grant.VerificationUri} manually.");
            }
        }

        string accessToken = await PollAccessTokenAsync(githubBaseUrl, grant, cancellationToken);
        if (showToken)
        {
            consoleOut.WriteLine($"GitHub token: {accessToken}");
        }

        GitHubUserIdentity identity = await GetUserAsync(githubApiBaseUrl, accessToken, cancellationToken);
        return (accessToken, identity);
    }

    internal static TimeSpan ComputePollRequestTimeout(int intervalSeconds, TimeSpan remainingUntilDeadline)
    {
        TimeSpan intervalCap = TimeSpan.FromSeconds(Math.Max(1, intervalSeconds));
        TimeSpan cap = intervalCap < MaxPollRequestTimeout ? intervalCap : MaxPollRequestTimeout;
        return remainingUntilDeadline < cap ? remainingUntilDeadline : cap;
    }

    private TimeoutScope CreateTimeoutScope(TimeSpan delay, CancellationToken cancellationToken) =>
        new(delay, _timeProvider, cancellationToken);

    private readonly struct TimeoutScope : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly ITimer _timer;

        public TimeoutScope(TimeSpan delay, TimeProvider timeProvider, CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _timer = timeProvider.CreateTimer(
                static state =>
                {
                    try
                    {
                        ((CancellationTokenSource)state!).Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                },
                _cts,
                delay,
                Timeout.InfiniteTimeSpan);
        }

        public CancellationToken Token => _cts.Token;

        public bool IsCancellationRequested => _cts.IsCancellationRequested;

        public void Dispose()
        {
            _timer.Dispose();
            _cts.Dispose();
        }
    }

    private static ByteArrayContent CreateJsonContent(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    private static byte[] BuildDeviceCodeRequestBody()
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("client_id", ClientId);
            writer.WriteString("scope", Scope);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildAccessTokenPollBody(string deviceCode)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("client_id", ClientId);
            writer.WriteString("device_code", deviceCode);
            writer.WriteString("grant_type", DeviceGrantType);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static bool TryParseDeviceCode(byte[] payload, out DeviceCodeGrant? grant)
    {
        grant = null;
        string deviceCode = string.Empty;
        string userCode = string.Empty;
        string verificationUri = string.Empty;
        int expiresIn = 0;
        int interval = 5;
        bool hasExpiresIn = false;

        var reader = new Utf8JsonReader(payload);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!JsonText.TryNameEquals(ref reader, "device_code", out bool isDeviceCode)
                || !JsonText.TryNameEquals(ref reader, "user_code", out bool isUserCode)
                || !JsonText.TryNameEquals(ref reader, "verification_uri", out bool isVerificationUri)
                || !JsonText.TryNameEquals(ref reader, "expires_in", out bool isExpiresIn)
                || !JsonText.TryNameEquals(ref reader, "interval", out bool isInterval))
            {
                return false;
            }

            if (isDeviceCode)
            {
                if (!reader.Read() || !JsonText.TryReadString(ref reader, out deviceCode))
                {
                    return false;
                }
            }
            else if (isUserCode)
            {
                if (!reader.Read() || !JsonText.TryReadString(ref reader, out userCode))
                {
                    return false;
                }
            }
            else if (isVerificationUri)
            {
                if (!reader.Read() || !JsonText.TryReadString(ref reader, out verificationUri))
                {
                    return false;
                }
            }
            else if (isExpiresIn)
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out expiresIn) || expiresIn <= 0)
                {
                    return false;
                }

                hasExpiresIn = true;
            }
            else if (isInterval)
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out interval) || interval < 0)
                {
                    return false;
                }
            }
            else
            {
                reader.Skip();
            }
        }

        if (deviceCode.Length == 0 || userCode.Length == 0 || !hasExpiresIn)
        {
            return false;
        }

        if (!Uri.TryCreate(verificationUri, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        grant = new DeviceCodeGrant(deviceCode, userCode, uri, expiresIn, interval);
        return true;
    }

    private readonly record struct PollParseResult(string? AccessToken, string? Error, bool Malformed);

    private static PollParseResult ParsePollBody(byte[] payload)
    {
        try
        {
            var reader = new Utf8JsonReader(payload);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return new PollParseResult(null, null, Malformed: true);
            }

            string? accessToken = null;
            string? error = null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (!JsonText.TryNameEquals(ref reader, "access_token", out bool isAccessToken)
                    || !JsonText.TryNameEquals(ref reader, "error", out bool isError))
                {
                    return new PollParseResult(null, null, Malformed: true);
                }

                if (isAccessToken)
                {
                    if (!reader.Read())
                    {
                        return new PollParseResult(null, null, Malformed: true);
                    }

                    if (reader.TokenType == JsonTokenType.String)
                    {
                        if (!JsonText.TryReadString(ref reader, out accessToken))
                        {
                            return new PollParseResult(null, null, Malformed: true);
                        }
                    }
                    else if (reader.TokenType != JsonTokenType.Null)
                    {
                        return new PollParseResult(null, null, Malformed: true);
                    }
                }
                else if (isError)
                {
                    if (!reader.Read())
                    {
                        return new PollParseResult(null, null, Malformed: true);
                    }

                    if (reader.TokenType == JsonTokenType.String)
                    {
                        if (!JsonText.TryReadString(ref reader, out error))
                        {
                            return new PollParseResult(null, null, Malformed: true);
                        }
                    }
                    else if (reader.TokenType != JsonTokenType.Null)
                    {
                        return new PollParseResult(null, null, Malformed: true);
                    }
                }
                else
                {
                    reader.Skip();
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                return new PollParseResult(null, null, Malformed: true);
            }

            if (string.IsNullOrEmpty(accessToken) && string.IsNullOrEmpty(error))
            {
                return new PollParseResult(null, null, Malformed: true);
            }

            return new PollParseResult(accessToken, error, Malformed: false);
        }
        catch (JsonException)
        {
            return new PollParseResult(null, null, Malformed: true);
        }
    }

    private static bool TryParseUserLogin(byte[] payload, out string login)
    {
        login = string.Empty;
        var reader = new Utf8JsonReader(payload);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!JsonText.TryNameEquals(ref reader, "login", out bool isLogin))
            {
                return false;
            }

            if (isLogin)
            {
                if (!reader.Read() || !JsonText.TryReadString(ref reader, out login))
                {
                    return false;
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return login.Length > 0;
    }
}
