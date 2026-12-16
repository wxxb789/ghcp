namespace Ghcp.Platform;

public sealed record M365BrokerFailure(
    M365FailureClass Class, int? Code, string Cause, IReadOnlyList<M365BackendFailure>? Entries = null)
{
    public int ExitClass => ExitClassFor(Class);

    internal static int ExitClassFor(M365FailureClass kind) =>
        kind is M365FailureClass.InteractionRequired or M365FailureClass.NoUniqueAccount
        or M365FailureClass.Cancelled ? 2 : 3;
}
