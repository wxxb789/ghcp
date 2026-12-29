using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ghcp.HostTests;

public static class HostFixture
{
    private static readonly HashSet<int> HandedOutPorts = [];

    public const string GitHubApiHost = "github.api.test";

    public const string CopilotApiHost = "copilot.api.test";

    public const string EditorApiHost = "editor.api.test";

    /// <summary>The editor-version URL every HostTest resolves against; the mock serves it.</summary>
    public const string EditorVersionUrl = "https://" + EditorApiHost + "/__mock/editor-version";

    public static int FindFreePort()
    {
        lock (HandedOutPorts)
        {
            while (true)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();

                if (HandedOutPorts.Add(port))
                {
                    return port;
                }
            }
        }
    }

    public static string NewTempDirectory(string prefix)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static string RepoRoot()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("repository root not found above " + AppContext.BaseDirectory);
    }

    public static string ScenariosDirectory() => Path.Combine(RepoRoot(), "bench", "scenarios");

    public static GhcpRuntimeOptions GhcpOptions(
        Func<HttpMessageHandler> primaryHandler,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true) =>
        GhcpOptions(new Uri($"https://{GitHubApiHost}/"), primaryHandler, editorVersion, useFunctionApplyPatch);

    public static GhcpRuntimeOptions GhcpOptions(
        Uri gitHubApiBaseUrl,
        Func<HttpMessageHandler> primaryHandler,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true) =>
        BuildOptions(gitHubApiBaseUrl, primaryHandler, editorVersion, useFunctionApplyPatch);

    private static GhcpRuntimeOptions BuildOptions(
        Uri gitHubApiBaseUrl,
        Func<HttpMessageHandler> primaryHandler,
        string editorVersion,
        bool useFunctionApplyPatch,
        TimeProvider? timeProvider = null,
        Func<double>? jitter = null,
        long upstreamQueueConcurrency = 10,
        int upstreamQueueMaxRetries = 1,
        int upstreamRecoveryBudgetSeconds = 60,
        long upstreamQueueBaseDelaySeconds = 2,
        long upstreamQueueMaxDelaySeconds = 60,
        long upstreamTimeoutSeconds = 1800,
        OverloadFallbackMap? overloadFallbacks = null,
        long rateLimitSeconds = 0,
        bool wait = false,
        bool manual = false,
        int? idleTimeoutSeconds = 120,
        bool responsesChatCompletionsFallback = false,
        bool crossWireReach = true,
        bool verbose = false,
        TextWriter? consoleOut = null,
        TextWriter? consoleError = null,
        IReadOnlyList<ModelRewrite>? modelRewrites = null,
        string? smallModel = null,
        bool compactUseSmallModel = false,
        bool acceptToolReference = false,
        IReadOnlyDictionary<string, string>? modelReasoningEfforts = null,
        bool responsesApiAutoCompactInput = false,
        bool responsesApiAutoContextManagement = false,
        IReadOnlyList<string>? responsesApiContextManagementModels = null,
        IReadOnlyList<ResponsesApiParameterFilter>? responsesApiParameterFilters = null,
        bool responsesApiParameterFiltersReplaceDefault = false,
        bool responsesOfficialEmulator = false,
        int responsesOfficialEmulatorTtlSeconds = 14400,
        bool runtimeStats = false) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 4141,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = gitHubApiBaseUrl,
            EditorVersion = editorVersion,
            ModelFallback = ModelFallbackSelection.CreateDefault(),
            UseFunctionApplyPatch = useFunctionApplyPatch,
            PrimaryHandlerFactory = () => new MockBaseGuard(primaryHandler()),
            TimeProvider = timeProvider,
            UpstreamJitter = jitter,
            UpstreamQueueConcurrency = upstreamQueueConcurrency,
            UpstreamQueueMaxRetries = upstreamQueueMaxRetries,
            UpstreamRecoveryBudgetSeconds = upstreamRecoveryBudgetSeconds,
            UpstreamQueueBaseDelaySeconds = upstreamQueueBaseDelaySeconds,
            UpstreamQueueMaxDelaySeconds = upstreamQueueMaxDelaySeconds,
            UpstreamTimeoutSeconds = upstreamTimeoutSeconds,
            OverloadFallbacks = overloadFallbacks ?? OverloadFallbackMap.Empty,
            RateLimitSeconds = rateLimitSeconds,
            Wait = wait,
            Manual = manual,
            IdleTimeoutSeconds = idleTimeoutSeconds,
            ResponsesChatCompletionsFallback = responsesChatCompletionsFallback,
            CrossWireReach = crossWireReach,
            Verbose = verbose,
            ConsoleOut = consoleOut,
            ConsoleError = consoleError,
            ModelRewrites = modelRewrites ?? Array.Empty<ModelRewrite>(),
            SmallModel = smallModel,
            CompactUseSmallModel = compactUseSmallModel,
            AcceptToolReference = acceptToolReference,
            ModelReasoningEfforts = modelReasoningEfforts ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ResponsesApiAutoCompactInput = responsesApiAutoCompactInput,
            ResponsesApiAutoContextManagement = responsesApiAutoContextManagement,
            ResponsesApiContextManagementModels =
                responsesApiContextManagementModels ?? Array.Empty<string>(),
            ResponsesApiParameterFilters =
                responsesApiParameterFilters ?? Array.Empty<ResponsesApiParameterFilter>(),
            ResponsesApiParameterFiltersReplaceDefault = responsesApiParameterFiltersReplaceDefault,
            ResponsesOfficialEmulator = responsesOfficialEmulator,
            ResponsesOfficialEmulatorTtlSeconds = responsesOfficialEmulatorTtlSeconds,
            RuntimeStats = runtimeStats,
        };

    public static async Task<HttpResponseMessage> PostChatAsync(HttpClient client, string path, byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    public static async Task<(WebApplication App, TestServer Server, MockStreamGate Gate)> StartMockAsync(
        int? tokenStatus = null,
        int? errorStatus = null,
        string? captureDirectory = null,
        string? tokenBody = null,
        bool holdStream = false,
        string? apiBaseOverride = null,
        string? modelsBody = null,
        TimeProvider? timeProvider = null)
    {
        string? runCaptureDirectory = Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR");

        var options = new MockUpstreamOptions
        {
            Port = 4141,
            ScenariosDirectory = ScenariosDirectory(),
            TokenStatus = tokenStatus,
            TokenBody = tokenBody,
            ErrorStatus = errorStatus,
            HoldStreamUntilReleased = holdStream,
            TimeProvider = timeProvider,
            ApiBaseOverride = apiBaseOverride ?? $"https://{CopilotApiHost}",
            CaptureDirectory = captureDirectory ?? runCaptureDirectory,
            MirrorCaptureDirectory = captureDirectory is null ? null : runCaptureDirectory,
        };

        WebApplication app = MockUpstreamApplication.Create(options, builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        if (modelsBody is not null)
        {
            app.Services.GetRequiredService<MockControlState>().SetModelsBody(modelsBody);
        }

        TestServer server = (TestServer)app.Services.GetRequiredService<IServer>();
        return (app, server, app.Services.GetRequiredService<MockStreamGate>());
    }

    public static async Task<TestApp> StartAsync(
        int? errorStatus = null,
        bool refuseChat = false,
        string? captureDirectory = null,
        bool holdStream = false,
        string? modelsBody = null,
        Func<HttpMessageHandler, HttpMessageHandler>? wrapPrimary = null,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true,
        TimeProvider? timeProvider = null,
        Func<double>? jitter = null,
        long upstreamQueueConcurrency = 10,
        int upstreamQueueMaxRetries = 1,
        int upstreamRecoveryBudgetSeconds = 60,
        long upstreamQueueBaseDelaySeconds = 2,
        long upstreamQueueMaxDelaySeconds = 60,
        long upstreamTimeoutSeconds = 1800,
        OverloadFallbackMap? overloadFallbacks = null,
        Action<WebApplicationBuilder>? configureBuilder = null,
        long rateLimitSeconds = 0,
        bool wait = false,
        bool manual = false,
        int? idleTimeoutSeconds = 120,
        bool responsesChatCompletionsFallback = false,
        bool crossWireReach = true,
        bool verbose = false,
        TextWriter? consoleOut = null,
        TextWriter? consoleError = null,
        IReadOnlyList<ModelRewrite>? modelRewrites = null,
        string? smallModel = null,
        bool compactUseSmallModel = false,
        bool acceptToolReference = false,
        IReadOnlyDictionary<string, string>? modelReasoningEfforts = null,
        bool responsesApiAutoCompactInput = false,
        bool responsesApiAutoContextManagement = false,
        IReadOnlyList<string>? responsesApiContextManagementModels = null,
        IReadOnlyList<ResponsesApiParameterFilter>? responsesApiParameterFilters = null,
        bool responsesApiParameterFiltersReplaceDefault = false,
        IReadOnlyList<IM365TokenBroker>? m365Brokers = null,
        RoutedAccountStartupInput? routed = null,
        Action<WebApplication>? configureApp = null,
        bool responsesOfficialEmulator = false,
        int responsesOfficialEmulatorTtlSeconds = 14400,
        IAccountIdentityRefresher? identityRefresher = null,
        IAccountModelRefresher? modelRefresher = null,
        bool runtimeStats = false,
        [CallerFilePath] string sourcePath = "")
    {
        if (timeProvider is null && HostTestTimeoutPolicyTests.MustInjectTimeProvider(sourcePath))
        {
            throw new InvalidOperationException("Recovery route proofs must inject a TimeProvider.");
        }

        (WebApplication mockApp, TestServer mockServer, MockStreamGate gate) = await StartMockAsync(
            tokenStatus: null,
            errorStatus: errorStatus,
            captureDirectory: captureDirectory,
            holdStream: holdStream,
            modelsBody: modelsBody,
            timeProvider: timeProvider);

        try
        {
            MockControlState control = mockApp.Services.GetRequiredService<MockControlState>();
            Func<HttpMessageHandler> primaryHandler = () => new RefusedUpstreamHandler(
                new M365MockRewriteHandler(mockServer.CreateHandler()),
                path => (refuseChat && path == MockEndpointMap.ChatPath) || control.TryRefuseScriptStep(path));
            if (wrapPrimary is not null)
            {
                Func<HttpMessageHandler> inner = primaryHandler;
                primaryHandler = () => wrapPrimary(inner());
            }

            var peer = new RemoteIpAccessor { Address = IPAddress.Loopback };
            GhcpRuntimeOptions options = BuildOptions(
                new Uri($"https://{GitHubApiHost}/"), primaryHandler, editorVersion, useFunctionApplyPatch,
                timeProvider, jitter, upstreamQueueConcurrency, upstreamQueueMaxRetries,
                upstreamRecoveryBudgetSeconds, upstreamQueueBaseDelaySeconds, upstreamQueueMaxDelaySeconds,
                upstreamTimeoutSeconds, overloadFallbacks, rateLimitSeconds, wait, manual, idleTimeoutSeconds,
                responsesChatCompletionsFallback, crossWireReach, verbose, consoleOut, consoleError,
                modelRewrites, smallModel, compactUseSmallModel,
                acceptToolReference, modelReasoningEfforts, responsesApiAutoCompactInput,
                responsesApiAutoContextManagement, responsesApiContextManagementModels,
                responsesApiParameterFilters, responsesApiParameterFiltersReplaceDefault,
                responsesOfficialEmulator, responsesOfficialEmulatorTtlSeconds, runtimeStats);
            Action<WebApplicationBuilder> builderAction = builder =>
                {
                    builder.WebHost.UseTestServer();
                    builder.Services.AddSingleton<IStartupFilter, TestServerRawTargetStartupFilter>();
                    builder.Services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(peer));
                    if (m365Brokers is not null)
                    {
                        builder.Services.RemoveAll<IM365TokenBroker>();
                        foreach (IM365TokenBroker broker in m365Brokers)
                        {
                            builder.Services.AddSingleton(broker);
                        }
                    }
                    configureBuilder?.Invoke(builder);
                    if (identityRefresher is not null)
                    {
                        builder.Services.RemoveAll<IAccountIdentityRefresher>();
                        builder.Services.AddSingleton(identityRefresher);
                    }

                    if (modelRefresher is not null)
                    {
                        builder.Services.RemoveAll<IAccountModelRefresher>();
                        builder.Services.AddSingleton(modelRefresher);
                    }
                };
            WebApplication ghcp = routed is null
                ? await GhcpApplication.CreateAsync(options, builderAction, CancellationToken.None)
                : await GhcpApplication.CreateAsync(options, routed, builderAction, CancellationToken.None);

            configureApp?.Invoke(ghcp);
            await ghcp.StartAsync();
            return new TestApp(
                ghcp,
                mockApp,
                ghcp.GetTestClient(),
                ScenariosDirectory(),
                gate,
                peer,
                control,
                mockServer.CreateClient());
        }
        catch
        {
            await StopAsync(mockApp);
            throw;
        }
    }

    public static async Task StopAsync(WebApplication app)
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
