namespace Ghcp.Features.M365Target;

/// <summary>The gateway refused the catalog request (401/403): an authorization failure, not a discovery outage.</summary>
public sealed class M365CatalogAccessDeniedException : Exception
{
    public M365CatalogAccessDeniedException(int status)
        : base($"M365 model catalog request failed with {status}; select a work account with gateway access and a Copilot subscription")
    {
        Status = status;
    }

    public int Status { get; }
}
