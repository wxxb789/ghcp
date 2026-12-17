namespace Ghcp.Features.GhcpConfiguration;

/// <summary>A configuration value the process must refuse (exit 1), not warn about.</summary>
public sealed class GhcpConfigurationException : Exception
{
    public GhcpConfigurationException(string message)
        : base(message)
    {
    }
}
