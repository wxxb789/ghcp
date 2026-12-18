using System.Net;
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

    public IWebProxy? UpstreamProxy { get; init; }

    public UpstreamTrustAnchors? TrustAnchors { get; init; }

    public TimeSpan? ShutdownTimeout { get; init; }

    public Func<HttpMessageHandler>? PrimaryHandlerFactory { get; init; }

    public Action<SocketsHttpHandler>? ConfigureSocketsHandler { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    public ModelFallbackSelection? ModelFallback { get; init; }

    public TextWriter? ConsoleOut { get; init; }

    public TextWriter? ConsoleError { get; init; }

    public override string ToString() => $"GhcpRuntimeOptions({Host}:{Port})";
}
