using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public const string TokenPath = "/copilot_internal/v2/token";

    public const string DeviceCodePath = "/login/device/code";

    public const string AccessTokenPath = "/login/oauth/access_token";

    public const string UserPath = "/user";

    public const string ChatPath = "/chat/completions";

    public const string MessagesPath = "/v1/messages";

    public const string CountTokensPath = "/v1/messages/count_tokens";

    public const string ResponsesPath = "/responses";

    public const string ResponsesInputTokensPath = "/responses/input_tokens";

    public const string ModelsPath = "/models";

    public const string UsagePath = "/copilot_internal/user";

    public const string EditorVersionPath = "/__mock/editor-version";

    /// <summary>The AUR PKGBUILD URL ghc-proxy and ghcp fetch by default for the editor version.</summary>
    public const string AurPkgbuildPath = "/cgit/aur.git/plain/PKGBUILD";

    public const string ControlPath = "/__mock/control";

    public const string NuGetFlatContainerPattern = "/v3-flatcontainer/{**path}";

    public const string NuGetV2Pattern = "/api/v2/package/{**path}";

    public const string NuGetRedirectPattern = "/__mock/nuget/redirect/{remaining:int}";
    /// <summary>The version the mock's PKGBUILD advertises; smoke and HostTests assert `vscode/<this>`.</summary>
    public const string EditorVersion = "1.999.888";

    public static byte[] EditorVersionBody { get; } =
        Encoding.UTF8.GetBytes(
            "# Maintainer: ghcp mock\npkgname=visual-studio-code-bin\npkgver=" + EditorVersion + "\npkgrel=1\n");

    public static byte[] UpstreamErrorBody { get; } =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""");

    public static byte[] UnauthorizedBody { get; } =
        Encoding.UTF8.GetBytes("""{"message":"mock upstream rejected the credentials"}""");

    public static byte[] ModelsBody { get; } =
        Encoding.UTF8.GetBytes(
            """
            {"data":[
              {"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5","supported_endpoints":["/chat/completions","/v1/messages","/responses"],"capabilities":{"tokenizer":"o200k_base","supports":{"tool_calls":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true,"reasoning_effort":["low","medium","high"]},"limits":{"max_output_tokens":32000}}},
              {"id":"claude-sonnet-5","name":"Claude Sonnet 5","supported_endpoints":["/chat/completions"],"capabilities":{"tokenizer":"cl100k_base"}},
              {"id":"claude-sonnet-4.5","vendor":null,"name":"Claude Sonnet 4.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"structured_outputs":true}}},
              {"id":"claude-haiku-4.5","vendor":"Anthropic","name":"Claude Haiku 4.5","supported_endpoints":["/chat/completions","/v1/messages"],"capabilities":{"limits":{"max_output_tokens":32000}}},
              {"id":"gpt-4.1","vendor":"OpenAI","name":"GPT-4.1","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{"tool_calls":true,"reasoning_effort":["low","medium","high"]},"limits":{"max_output_tokens":32000}}},
              {"id":"grok-4.5","vendor":"xAI","name":"Grok 4.5","supported_endpoints":["/responses"],"capabilities":{"supports":{"tool_calls":true,"reasoning_effort":["low","medium","high"]},"limits":{"max_output_tokens":32000}}},
              {"id":"mock-responses-only","name":"Mock Responses Only","supported_endpoints":["/responses"],"capabilities":{"tokenizer":"mock_unknown","supports":{"reasoning_effort":["low","medium","high"]},"limits":{"max_prompt_tokens":200000,"max_output_tokens":32000}}},
              {"id":"mock-chat-responses","name":"Mock Chat and Responses","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"tokenizer":"mock_unknown","supports":{"reasoning_effort":["low","medium","high"]}}}
            ]}
            """);

    /// <summary>A usage fixture (types/github.ts:41-52) whose `overage_count` is written as `1.0` and whose
    /// whitespace and key order prove the verbatim relay. Three snapshots: premium 3/300 used, chat
    /// entitlement 0, completions 750/1000 used.</summary>
    public static byte[] UsageBody { get; } =
        Encoding.UTF8.GetBytes(
            """
            {"access_type_sku":"copilot_individual","analytics_tracking_id":"mock-tracking-id","assigned_date":"2026-01-02","can_signup_for_limited":false,"chat_enabled":true,"copilot_plan":"individual","organization_login_list":[],"organization_list":[],"quota_reset_date":"2026-02-01","quota_snapshots":{"chat":{"entitlement":0,"overage_count":1.0,"overage_permitted":false,"percent_remaining":100,"quota_id":"chat","quota_remaining":0,"remaining":0,"unlimited":false},"completions":{"entitlement":1000,"overage_count":0,"overage_permitted":false,"percent_remaining":25,"quota_id":"completions","quota_remaining":250,"remaining":250,"unlimited":false},"premium_interactions":{"entitlement":300,"overage_count":0,"overage_permitted":false,"percent_remaining":99,"quota_id":"premium_interactions","quota_remaining":297,"remaining":297,"unlimited":false}}}
            """);

    public static (string Name, string Value)[] ErrorHeaders { get; } =
    [
        ("retry-after", "7"),
        ("x-ratelimit-remaining", "0"),
        ("x-github-request-id", "mock-request-id-0001"),
        ("x-request-id", "mock-correlation-0001"),
    ];

    public static void Map(WebApplication app)
    {
        app.MapGet(TokenPath, HandleTokenAsync);
        app.MapPost(DeviceCodePath, HandleDeviceCodeAsync);
        app.MapPost(AccessTokenPath, HandleAccessTokenAsync);
        app.MapGet(UserPath, HandleUserAsync);
        app.MapPost(ChatPath, HandleChatAsync);
        app.MapPost(MessagesPath, HandleMessagesAsync);
        app.MapPost(ResponsesPath, HandleResponsesAsync);
        app.MapPost(ResponsesInputTokensPath, HandleResponsesInputTokensAsync);
        app.MapGet("/responses/{id}/input_items", HandleResponsesInputItemsAsync);
        app.MapGet("/responses/{id}", HandleResponsesRetrieveAsync);
        app.MapDelete("/responses/{id}", HandleResponsesDeleteAsync);
        app.MapGet(ModelsPath, HandleModelsAsync);
        app.MapGet(UsagePath, HandleUsageAsync);
        app.MapGet(EditorVersionPath, HandleEditorVersionAsync);
        app.MapGet(AurPkgbuildPath, HandleEditorVersionAsync);
        app.MapPost(ControlPath, HandleControlAsync);
        app.MapGet(NuGetFlatContainerPattern, HandleNuGetPrimaryAsync);
        app.MapGet(NuGetV2Pattern, HandleNuGetV2Async);
        app.MapGet(NuGetRedirectPattern, HandleNuGetRedirectAsync);
        MapEmbeddings(app);
        MapImages(app);
        MapDecisions(app);
    }

    private static async Task HandleNuGetPrimaryAsync(
        HttpContext context, MockNuGetFeed feed, MockUpstreamOptions options)
    {
        feed.Record(context);
        if (options.NuGetRedirectCount > 0)
        {
            string scheme = options.NuGetRedirectScheme ?? "https";
            string host = options.NuGetRedirectHost ?? context.Request.Host.Value ?? "127.0.0.1";
            context.Response.StatusCode = StatusCodes.Status302Found;
            context.Response.Headers.Location = $"{scheme}://{host}{MockNuGetFeed.RedirectPrefix}{options.NuGetRedirectCount - 1}";
            return;
        }

        if (options.NuGetPrimaryStatus is int status)
        {
            if (status is StatusCodes.Status204NoContent or StatusCodes.Status205ResetContent or StatusCodes.Status304NotModified)
            {
                context.Response.StatusCode = status;
                return;
            }

            await WriteJsonAsync(context, status, UpstreamErrorBody);
            return;
        }

        await ServeNuGetPackageAsync(context, feed, options, truncated: false);
    }

    private static async Task HandleNuGetRedirectAsync(
        HttpContext context, int remaining, MockNuGetFeed feed, MockUpstreamOptions options)
    {
        feed.Record(context);
        if (remaining > 0)
        {
            string scheme = options.NuGetRedirectScheme ?? context.Request.Scheme;
            string host = options.NuGetRedirectHost ?? context.Request.Host.Value ?? "127.0.0.1";
            context.Response.StatusCode = StatusCodes.Status302Found;
            context.Response.Headers.Location = $"{scheme}://{host}{MockNuGetFeed.RedirectPrefix}{remaining - 1}";
            return;
        }

        await ServeNuGetPackageAsync(context, feed, options, truncated: false);
    }

    private static Task HandleNuGetV2Async(
        HttpContext context, MockNuGetFeed feed, MockUpstreamOptions options)
    {
        feed.Record(context);
        return ServeNuGetPackageAsync(context, feed, options, truncated: false);
    }

    private static async Task ServeNuGetPackageAsync(
        HttpContext context, MockNuGetFeed feed, MockUpstreamOptions options, bool truncated)
    {
        byte[]? package = feed.Package();
        if (package is null)
        {
            await WriteJsonAsync(context, StatusCodes.Status404NotFound, UpstreamErrorBody);
            return;
        }

        byte[] body = package;
        if (options.NuGetOversizeBytes > 0)
        {
            body = new byte[package.Length + options.NuGetOversizeBytes];
            Buffer.BlockCopy(package, 0, body, 0, package.Length);
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/octet-stream";
        if (!options.NuGetLyingLength)
        {
            context.Response.ContentLength = body.Length;
        }

        if (options.NuGetStall)
        {
            await context.Response.Body.WriteAsync(body.AsMemory(0, 1), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using CancellationTokenRegistration registration =
                context.RequestAborted.Register(() => stopped.TrySetResult());
            await stopped.Task;
            return;
        }

        if (options.NuGetTruncate || truncated)
        {
            int half = body.Length / 2;
            await context.Response.Body.WriteAsync(body.AsMemory(0, half), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            return;
        }

        if (options.NuGetReset)
        {
            int half = body.Length / 2;
            await context.Response.Body.WriteAsync(body.AsMemory(0, half), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            context.Abort();
            return;
        }

        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    private static async Task HandleEditorVersionAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture)
    {
        capture.Append(context.Request.Path.Value ?? EditorVersionPath, [], context.Request, credentialsValid: true);
        control.IncrementPath(EditorVersionPath);
        if (await TryWriteScriptAsync(context, control, EditorVersionPath))
        {
            return;
        }

        int status = control.EditorVersionStatus ?? StatusCodes.Status200OK;
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain";
        await context.Response.Body.WriteAsync(EditorVersionBody, context.RequestAborted);
    }

    private static string BaseUrl(HttpContext context, MockUpstreamOptions options) =>
        options.Port == 0
            ? string.Concat(context.Request.Scheme, "://", context.Request.Host)
            : MockUpstreamApplication.BuildUrl(options.Port);

    private static async Task HandleDeviceCodeAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockCaptureWriter capture,
        MockControlState control)
    {
        byte[] body = await ReadBodyAsync(context.Request, context.RequestAborted);
        capture.Append(DeviceCodePath, body, context.Request, credentialsValid: true);
        control.IncrementPath(DeviceCodePath);

        if (await TryWriteScriptAsync(context, control, DeviceCodePath))
        {
            return;
        }

        if (options.DeviceCodeStatus is int status)
        {
            await WriteJsonAsync(context, status, UpstreamErrorBody);
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        string verificationUri = BaseUrl(context, options) + "/login/device";
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("device_code", MockCredentials.ExpectedDeviceCode);
            writer.WriteString("user_code", MockCredentials.ExpectedUserCode);
            writer.WriteString("verification_uri", verificationUri);
            writer.WriteNumber("expires_in", options.DeviceCodeExpiresIn);
            writer.WriteNumber("interval", options.DeviceCodeInterval);
            writer.WriteEndObject();
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, buffer.WrittenSpan.ToArray());
    }

    private static async Task HandleAccessTokenAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture)
    {
        byte[] body = await ReadBodyAsync(context.Request, context.RequestAborted);
        bool validRequest = ValidateDevicePollBody(body);
        capture.Append(AccessTokenPath, body, context.Request, validRequest);
        control.IncrementPath(AccessTokenPath);

        if (await TryWriteScriptAsync(context, control, AccessTokenPath))
        {
            return;
        }

        if (!validRequest)
        {
            await WriteJsonAsync(
                context,
                StatusCodes.Status200OK,
                Encoding.UTF8.GetBytes("""{"error":"incorrect_device_code"}"""));
            return;
        }

        string step = control.NextDeviceScriptStep();
        switch (step)
        {
            case "pending":
                await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes("""{"error":"authorization_pending"}"""));
                return;
            case "slow_down":
                await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes("""{"error":"slow_down"}"""));
                return;
            case "expired":
                await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes("""{"error":"expired_token"}"""));
                return;
            case "denied":
                await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes("""{"error":"access_denied"}"""));
                return;
            case "500":
                await WriteJsonAsync(context, StatusCodes.Status500InternalServerError, UpstreamErrorBody);
                return;
            case "malformed":
                await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes("<html>not json</html>"));
                return;
            case "token":
                await WriteJsonAsync(
                    context,
                    StatusCodes.Status200OK,
                    Encoding.UTF8.GetBytes(
                        $"{{\"access_token\":\"{MockCredentials.DeviceFlowGitHubToken}\",\"token_type\":\"bearer\",\"scope\":\"read:user\"}}"));
                return;
            default:
                await WriteJsonAsync(
                    context,
                    StatusCodes.Status200OK,
                    Encoding.UTF8.GetBytes($"{{\"error\":\"{step}\"}}"));
                return;
        }
    }

    private static async Task HandleUserAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockControlState control,
        MockCaptureWriter capture)
    {
        MockAccount? account = control.HasAccounts ? control.FindAccountByGitHubToken(context.Request.Headers.Authorization.ToString()) : null;
        bool credentialsValid = control.HasAccounts
            ? account is not null
            : IsAcceptedGitHubToken(context.Request, options);
        capture.Append(UserPath, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(UserPath);

        if (await TryWriteScriptAsync(context, control, UserPath))
        {
            return;
        }

        if (control.UserStatus is int status)
        {
            await WriteJsonAsync(context, status, status == 401 ? UnauthorizedBody : UpstreamErrorBody);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteJsonAsync(
            context,
            StatusCodes.Status200OK,
            Encoding.UTF8.GetBytes($"{{\"login\":\"{MockCredentials.MockUserLogin}\"}}"));
    }

    private static async Task HandleTokenAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockControlState control,
        MockCaptureWriter capture)
    {
        MockAccount? account = control.HasAccounts ? control.FindAccountByGitHubToken(context.Request.Headers.Authorization.ToString()) : null;
        bool credentialsValid = control.HasAccounts
            ? account is not null
            : IsAcceptedGitHubToken(context.Request, options);
        capture.Append(TokenPath, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(TokenPath);
        if (account is not null) control.IncrementAccountPath(account.Name, TokenPath);

        if (await TryWriteScriptAsync(context, control, TokenPath, account?.Name))
        {
            return;
        }

        if (control.TokenStatus is int status)
        {
            await WriteJsonAsync(context, status, UpstreamErrorBody);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (!control.HasAccounts && options.TokenBody is string tokenBody)
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes(tokenBody));
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        string issuedToken = account is not null
            ? control.IssueAccountCopilotToken(account)
            : control.IssueCopilotToken();
        string apiBase = options.ApiBaseOverride ?? ((context.Request.IsHttps
            ? $"https://127.0.0.1:{context.Connection.LocalPort}"
            : BaseUrl(context, options)) + options.ApiBaseSuffix);
        int refreshIn = options.TokenRefreshIn ?? 1500;
        long expiresAt = options.TokenExpiresAt
            ?? (options.TimeProvider ?? TimeProvider.System).GetUtcNow().AddSeconds(refreshIn + 300).ToUnixTimeSeconds();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("token", issuedToken);
            writer.WriteNumber("expires_at", expiresAt);
            writer.WriteNumber("refresh_in", refreshIn);
            if (!options.OmitEndpointsApi)
            {
                writer.WriteStartObject("endpoints");
                writer.WriteString("api", apiBase);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, buffer.WrittenSpan.ToArray());
    }

    private static async Task HandleChatAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockScenarioStore scenarios,
        MockControlState control,
        MockCaptureWriter capture,
        MockStreamGate gate)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = control.FindAccountByBearer(context.Request.Headers.Authorization.ToString());
        bool credentialsValid = control.HasAccounts
            ? account is not null && control.IsCopilotTokenActive(account.CopilotToken)
            : MockCredentials.AcceptsCopilotRequest(context.Request, control.IsCopilotTokenActive);
        capture.Append(ChatPath, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(ChatPath);
        if (account is not null) control.IncrementAccountPath(account.Name, ChatPath);

        if (await TryWriteScriptAsync(context, control, ChatPath, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (options.TtfbMs > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(options.TtfbMs), TimeProvider.System, context.RequestAborted);
        }

        if (IsStreaming(requestBody, readChatModel: true, out bool s5Model))
        {
            await WriteSseAsync(context, scenarios.Require(s5Model ? "S5" : "S2").Response, options, gate, s5Model ? "S5" : "S2");
        }
        else
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, scenarios.Require("S1").Response);
        }
    }

    private static async Task HandleModelsAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture,
        MockModelsGate gate)
    {
        MockAccount? account = control.FindAccountByBearer(context.Request.Headers.Authorization.ToString());
        bool credentialsValid = !control.HasAccounts || account is not null;
        capture.Append(ModelsPath, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(ModelsPath);
        if (account is not null) control.IncrementAccountPath(account.Name, ModelsPath);

        if (await TryWriteScriptAsync(context, control, ModelsPath, account?.Name))
        {
            return;
        }

        if (gate.Held)
        {
            await gate.Released.WaitAsync(context.RequestAborted);
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (control.ModelsStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (control.ModelsBody is string raw)
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes(raw));
            return;
        }

        if (account?.ModelsBody is string accountModels)
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes(accountModels));
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, ModelsBody);
    }

    private static async Task HandleMessagesAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockScenarioStore scenarios,
        MockControlState control,
        MockCaptureWriter capture,
        MockStreamGate gate)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = control.FindAccountByBearer(context.Request.Headers.Authorization.ToString());
        bool credentialsValid = control.HasAccounts
            ? account is not null && control.IsCopilotTokenActive(account.CopilotToken)
            : MockCredentials.AcceptsCopilotRequest(context.Request, control.IsCopilotTokenActive);
        capture.Append(MessagesPath, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(MessagesPath);
        if (account is not null) control.IncrementAccountPath(account.Name, MessagesPath);

        if (await TryWriteScriptAsync(context, control, MessagesPath, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (options.TtfbMs > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(options.TtfbMs), TimeProvider.System, context.RequestAborted);
        }

        if (IsStreaming(requestBody))
        {
            await WriteSseAsync(context, scenarios.Require("S4").Response, options, gate, "S4");
        }
        else
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, scenarios.Require("S3").Response);
        }
    }

    private static async Task HandleUsageAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture)
    {
        MockAccount? account = control.FindAccountByGitHubToken(context.Request.Headers.Authorization.ToString());
        capture.Append(UsagePath, [], context.Request, credentialsValid: true, account?.Name);
        control.IncrementPath(UsagePath);
        if (account is not null) control.IncrementAccountPath(account.Name, UsagePath);

        if (await TryWriteScriptAsync(context, control, UsagePath))
        {
            return;
        }

        if (control.UsageStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (control.UsageBody is string raw)
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(raw), context.RequestAborted);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.Body.WriteAsync(UsageBody, context.RequestAborted);
    }

    private static async Task HandleControlAsync(HttpContext context, MockControlState control, MockModelsGate gate)
    {
        byte[] body = await ReadBodyAsync(context.Request, context.RequestAborted);

        using (JsonDocument document = JsonDocument.Parse(body))
        {
            JsonElement root = document.RootElement;

            ApplyScriptControl(root, control);

            if (root.TryGetProperty("errorStatus", out JsonElement errorProp))
            {
                control.SetErrorStatus(errorProp.ValueKind == JsonValueKind.Number ? errorProp.GetInt32() : null);
            }

            if (root.TryGetProperty("tokenStatus", out JsonElement tokenStatusProp))
            {
                control.SetTokenStatus(tokenStatusProp.ValueKind == JsonValueKind.Number ? tokenStatusProp.GetInt32() : null);
            }

            if (root.TryGetProperty("userStatus", out JsonElement userStatusProp))
            {
                control.SetUserStatus(userStatusProp.ValueKind == JsonValueKind.Number ? userStatusProp.GetInt32() : null);
            }

            if (root.TryGetProperty("modelsStatus", out JsonElement modelsStatusProp))
            {
                control.SetModelsStatus(modelsStatusProp.ValueKind == JsonValueKind.Number ? modelsStatusProp.GetInt32() : null);
            }

            if (root.TryGetProperty("modelsBody", out JsonElement modelsBodyProp))
            {
                control.SetModelsBody(modelsBodyProp.ValueKind == JsonValueKind.String ? modelsBodyProp.GetString() : null);
            }

            if (root.TryGetProperty("usageStatus", out JsonElement usageStatusProp))
            {
                control.SetUsageStatus(usageStatusProp.ValueKind == JsonValueKind.Number ? usageStatusProp.GetInt32() : null);
            }

            if (root.TryGetProperty("usageBody", out JsonElement usageBodyProp))
            {
                control.SetUsageBody(usageBodyProp.ValueKind == JsonValueKind.String ? usageBodyProp.GetString() : null);
            }

            if (root.TryGetProperty("editorVersionStatus", out JsonElement editorVersionStatusProp))
            {
                control.SetEditorVersionStatus(
                    editorVersionStatusProp.ValueKind == JsonValueKind.Number
                        ? editorVersionStatusProp.GetInt32()
                        : null);
            }

            if (root.TryGetProperty("modelsDelayGate", out JsonElement modelsGateProp))
            {
                if (modelsGateProp.ValueKind == JsonValueKind.True)
                {
                    gate.Hold();
                }
                else
                {
                    gate.Release();
                }
            }

            if (root.TryGetProperty("revokeCopilotTokens", out JsonElement revokeProp)
                && revokeProp.ValueKind == JsonValueKind.True)
            {
                control.RevokeAllCopilotTokens();
            }
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static bool IsAcceptedGitHubToken(HttpRequest request, MockUpstreamOptions options)
    {
        if (!string.IsNullOrEmpty(options.AcceptedGitHubToken))
        {
            return string.Equals(
                request.Headers.Authorization.ToString(),
                "token " + options.AcceptedGitHubToken,
                StringComparison.Ordinal);
        }

        return MockCredentials.AcceptsGitHubToken(request);
    }

    private static bool ValidateDevicePollBody(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            string? clientId = root.TryGetProperty("client_id", out JsonElement c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
            string? deviceCode = root.TryGetProperty("device_code", out JsonElement d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()
                : null;
            string? grantType = root.TryGetProperty("grant_type", out JsonElement g) && g.ValueKind == JsonValueKind.String
                ? g.GetString()
                : null;

            return string.Equals(clientId, MockCredentials.DeviceClientId, StringComparison.Ordinal)
                && string.Equals(deviceCode, MockCredentials.ExpectedDeviceCode, StringComparison.Ordinal)
                && string.Equals(grantType, MockCredentials.DeviceGrantType, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await request.Body.CopyToAsync(stream, cancellationToken);
        return stream.ToArray();
    }

    private static Task WriteJsonAsync(HttpContext context, int status, byte[] body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }

    private static Task WriteErrorAsync(HttpContext context, int status)
    {
        foreach ((string name, string value) in ErrorHeaders)
        {
            context.Response.Headers[name] = value;
        }

        return WriteJsonAsync(context, status, UpstreamErrorBody);
    }

    private static async Task WriteSseAsync(
        HttpContext context,
        byte[] response,
        MockUpstreamOptions options,
        MockStreamGate gate,
        string scenario)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";

        Stream body = context.Response.Body;
        int start = 0;
        bool firstFrame = true;

        while (start < response.Length)
        {
            int end = FindFrameEnd(response, start);
            if (options.StampEvents)
            {
                byte[] frame = response.AsMemory(start, end - start).ToArray();
                long ticks = (options.TimeProvider ?? TimeProvider.System).GetTimestamp();
                await body.WriteAsync(MockEventStamper.StampFrame(frame, scenario, ticks), context.RequestAborted);
            }
            else
            {
                await body.WriteAsync(response.AsMemory(start, end - start), context.RequestAborted);
            }

            await body.FlushAsync(context.RequestAborted);
            start = end;

            if (firstFrame && options.HoldStreamUntilReleased)
            {
                firstFrame = false;
                await gate.Released.WaitAsync(context.RequestAborted);
            }
            else if (options.InterEventMs > 0 && start < response.Length)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.InterEventMs), TimeProvider.System, context.RequestAborted);
            }
        }
    }

    private static int FindFrameEnd(byte[] response, int start)
    {
        for (int i = start; i + 1 < response.Length; i++)
        {
            if (response[i] == (byte)'\n' && response[i + 1] == (byte)'\n')
            {
                return i + 2;
            }
        }

        return response.Length;
    }
}
