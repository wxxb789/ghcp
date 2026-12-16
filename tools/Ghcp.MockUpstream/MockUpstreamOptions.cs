namespace Ghcp.MockUpstream;

public sealed record MockUpstreamOptions
{
    public required int Port { get; init; }

    public int TtfbMs { get; init; }

    public int InterEventMs { get; init; }

    public int? ErrorStatus { get; init; }

    public int? TokenStatus { get; init; }

    public string? TokenBody { get; init; }

    public bool HoldStreamUntilReleased { get; init; }

    public string? ApiBaseOverride { get; init; }

    public required string ScenariosDirectory { get; init; }

    public string? CaptureDirectory { get; init; }

    public override string ToString() => $"MockUpstreamOptions({Port})";
}
