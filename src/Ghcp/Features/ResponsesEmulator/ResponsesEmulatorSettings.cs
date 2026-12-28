namespace Ghcp.Features.ResponsesEmulator;

/// <summary>Per-runtime emulator state settings resolved from <c>GhcpRuntimeOptions</c>.</summary>
public sealed record ResponsesEmulatorSettings(
    bool Enabled = false,
    int TtlSeconds = 14400,
    int MaxTotalEntries = ResponsesEmulatorState.DefaultMaxTotalEntries,
    TimeSpan? SweepInterval = null,
    TimeProvider? TimeProvider = null);
