namespace Ghcp.Platform;

public enum M365FailureClass
{
    Unavailable,
    Installable,
    InteractionRequired,
    NoUniqueAccount,
    Cancelled,
    Backend,
    Timeout,
}
