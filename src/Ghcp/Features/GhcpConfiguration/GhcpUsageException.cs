namespace Ghcp.Features.GhcpConfiguration;

/// <summary>A command-line or environment usage error (exit 2).</summary>
public sealed class GhcpUsageException : Exception
{
    public GhcpUsageException(string message)
        : base(message)
    {
    }
}
