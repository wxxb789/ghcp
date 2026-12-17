namespace Ghcp.Platform;

public sealed record M365BackendFailure(string Backend, M365FailureClass Class, int? Code, string Cause);
