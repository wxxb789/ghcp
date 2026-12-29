using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

public sealed record M365BackendStatus(
    string Backend,
    M365AvailabilityKind Availability,
    string? Cause,
    M365BackendInstallState InstallState,
    string? PinnedVersion = null);
