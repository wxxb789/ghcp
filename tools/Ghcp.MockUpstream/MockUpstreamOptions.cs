namespace Ghcp.MockUpstream;

public sealed record MockUpstreamOptions
{
    public required int Port { get; init; }

    public int TtfbMs { get; init; }

    public int InterEventMs { get; init; }

    public int? ErrorStatus { get; init; }

    public int? TokenStatus { get; init; }

    public string? TokenBody { get; init; }

    public int? TokenRefreshIn { get; init; }

    public long? TokenExpiresAt { get; init; }

    public bool OmitEndpointsApi { get; init; }

    public int DeviceCodeInterval { get; init; } = 5;

    public int DeviceCodeExpiresIn { get; init; } = 900;

    public int? DeviceCodeStatus { get; init; }

    public string? DeviceScript { get; init; }

    public int? UserStatus { get; init; }

    public string? AcceptedGitHubToken { get; init; }

    public bool HoldStreamUntilReleased { get; init; }

    public string? ApiBaseOverride { get; init; }

    public int? ConnectProxyPort { get; init; }

    public int? TlsPort { get; init; }

    public string? RequiredSocksCredentials { get; init; }

    public string? ProxyLogPath { get; init; }

    public required string ScenariosDirectory { get; init; }

    public string? CaptureDirectory { get; init; }

    public override string ToString() => $"MockUpstreamOptions({Port})";
}
