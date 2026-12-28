namespace Ghcp.Kernel.UpstreamCredentials;

/// <summary>A route target's credential source could not acquire a bearer token; the cause is bounded and redacted.</summary>
public sealed class UpstreamTargetUnavailableException : Exception
{
    public UpstreamTargetUnavailableException(string cause)
        : base(cause)
    {
        Cause = cause;
    }

    public string Cause { get; }
}
