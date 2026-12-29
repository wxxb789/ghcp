using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Features.StartCommand;

public sealed record StartCommandOptions(
    string? Host,
    string? Port,
    string? GitHubToken,
    string? GitHubApiBaseUrl,
    string? GitHubBaseUrl = null,
    string? AccountType = null,
    bool ShowToken = false,
    bool OpenBrowser = false,
    bool Verbose = false,
    bool ProxyEnv = false)
{
    public string? UpstreamQueueConcurrency { get; init; }

    public string? UpstreamQueueMaxRetries { get; init; }

    public string? UpstreamRecoveryBudgetSeconds { get; init; }

    public string? UpstreamQueueBaseDelaySeconds { get; init; }

    public string? UpstreamQueueMaxDelaySeconds { get; init; }

    public string? UpstreamTimeoutSeconds { get; init; }

    public string? IdleTimeoutSeconds { get; init; }

    public string? RateLimitSeconds { get; init; }

    public bool Wait { get; init; }

    public bool Manual { get; init; }

    public bool DumpFailedPayloads { get; init; }

    public bool ClaudeCode { get; init; }

    public string? GheDomain { get; init; }

    public string? Upstream { get; init; }

    public string? MscAuthAccount { get; init; }

    public bool RuntimeStats { get; init; }

    public Action<IServiceCollection>? ConfigureServices { get; init; }

    public Func<HttpMessageHandler>? PrimaryHandlerFactory { get; init; }

    public TimeSpan? ShutdownTimeout { get; init; }

    public Action<SocketsHttpHandler>? ConfigureSocketsHandler { get; init; }

    /// <summary>
    /// Test seam: when set, Kestrel binds an ephemeral loopback port instead of the resolved one and this
    /// callback receives the URL it actually bound, before the banner is written. The CLI never sets it, so
    /// `--port 0` stays exit 2; in-process tests bind port 0 themselves instead of racing for a free port.
    /// </summary>
    public Action<string>? BindEphemeralPort { get; init; }

    public override string ToString() => $"StartCommandOptions({Host ?? "?"}:{Port ?? "?"})";
}
