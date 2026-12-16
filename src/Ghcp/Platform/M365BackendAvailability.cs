namespace Ghcp.Platform;

public sealed record M365BackendAvailability(M365AvailabilityKind Kind, string? Cause = null, int? Code = null);
