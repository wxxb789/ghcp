namespace Ghcp.Features.SelfcheckCommand;

/// <summary>One named runtime probe, run lazily and sequentially by the handler.</summary>
public sealed record SelfcheckProbe(
    string Name,
    Func<CancellationToken, ValueTask<SelfcheckResult.RuntimeProbe>> Run);
