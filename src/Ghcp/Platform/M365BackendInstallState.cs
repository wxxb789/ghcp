namespace Ghcp.Platform;

public sealed record M365BackendInstallState(
    M365InstallKind Kind, string? Path = null, string? Version = null, bool? Verified = null, string? Cause = null)
{
    public static M365BackendInstallState NotApplicable { get; } = new(M365InstallKind.NotApplicable);
}
