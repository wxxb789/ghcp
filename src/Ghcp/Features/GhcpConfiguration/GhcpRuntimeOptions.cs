using System.Net;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.GhcpConfiguration;

public sealed class GhcpRuntimeOptions
{
    public const string DefaultHost = "127.0.0.1";

    public const int DefaultPort = 4141;

    public string Host { get; init; } = DefaultHost;

    public int Port { get; init; } = DefaultPort;

    public required string GitHubToken { get; init; }

    public required Uri GitHubApiBaseUrl { get; init; }

    public string AccountType { get; init; } = "individual";

    public bool ShowToken { get; init; }

    public bool Verbose { get; init; }

    /// <summary>The resolved editor version, injected before the first GitHub API call.</summary>
    public string EditorVersion { get; init; } = CopilotHeaders.FallbackEditorVersion;

    public IWebProxy? UpstreamProxy { get; init; }

    public UpstreamTrustAnchors? TrustAnchors { get; init; }

    public TimeSpan? ShutdownTimeout { get; init; }

    public Func<HttpMessageHandler>? PrimaryHandlerFactory { get; init; }

    public Action<SocketsHttpHandler>? ConfigureSocketsHandler { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    public ModelFallbackSelection? ModelFallback { get; init; }

    public bool UseFunctionApplyPatch { get; init; } = true;

    public TextWriter? ConsoleOut { get; init; }

    public TextWriter? ConsoleError { get; init; }

    public override string ToString() => $"GhcpRuntimeOptions({Host}:{Port})";
}
