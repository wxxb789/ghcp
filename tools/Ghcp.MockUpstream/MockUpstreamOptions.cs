namespace Ghcp.MockUpstream;

public sealed record MockUpstreamOptions
{
    /// <summary>0 binds an OS-assigned port; endpoints then report the request authority instead of this number.</summary>
    public required int Port { get; init; }

    public int TtfbMs { get; init; }

    public int InterEventMs { get; init; }

    public int? ErrorStatus { get; init; }

    public int? TokenStatus { get; init; }

    public string? TokenBody { get; init; }

    public int? TokenRefreshIn { get; init; }

    public long? TokenExpiresAt { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    public bool OmitEndpointsApi { get; init; }

    public int DeviceCodeInterval { get; init; } = 5;

    public int DeviceCodeExpiresIn { get; init; } = 900;

    public int? DeviceCodeStatus { get; init; }

    public string? DeviceScript { get; init; }

    public int? UserStatus { get; init; }

    public string? AcceptedGitHubToken { get; init; }

    /// <summary>
    /// Optional ordered account list for multi-account routing tests. Empty by default: every
    /// existing mock behavior stays byte-identical.
    /// </summary>
    public IReadOnlyList<MockAccount> Accounts { get; init; } = [];

    public bool HoldStreamUntilReleased { get; init; }

    public string? ApiBaseOverride { get; init; }

    /// <summary>Appended to the derived api base (ignored when <see cref="ApiBaseOverride"/> is set).</summary>
    public string ApiBaseSuffix { get; init; } = "";

    public int? ConnectProxyPort { get; init; }

    public int? TlsPort { get; init; }

    public int? TlsFrontPort { get; init; }

    public string? TlsFrontDirectory { get; init; }

    public bool StampEvents { get; init; }

    /// <summary>Publish catalog limits required by the ghc-proxy benchmark baseline (S6).</summary>
    public bool BenchModelLimits { get; init; }

    public string? RequiredSocksCredentials { get; init; }

    public string? ProxyLogPath { get; init; }

    public string? NuGetPackagePath { get; init; }

    public int? NuGetPrimaryStatus { get; init; }

    public int NuGetRedirectCount { get; init; }

    public string? NuGetRedirectScheme { get; init; }

    public string? NuGetRedirectHost { get; init; }

    public bool NuGetTruncate { get; init; }

    public bool NuGetReset { get; init; }

    public int NuGetOversizeBytes { get; init; }

    public bool NuGetLyingLength { get; init; }

    public bool NuGetStall { get; init; }

    public string? NuGetLogPath { get; init; }

    public required string ScenariosDirectory { get; init; }

    public string? CaptureDirectory { get; init; }

    /// <summary>
    /// When set, the mock serves only the scripted Anthropic Messages surface and the `GET /` probe; every
    /// other request is unlisted. Used by `corpus-capture`.
    /// </summary>
    public string? MessagesScriptPath { get; init; }

    /// <summary>Optional second capture log that mirrors every request when a test overrides the run's capture directory.</summary>
    public string? MirrorCaptureDirectory { get; init; }

    public override string ToString() => $"MockUpstreamOptions({Port})";
}
