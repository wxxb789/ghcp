namespace Ghcp.Features.GhcpConfiguration;

/// <summary>One config.json key failed its schema (resilient warning path).</summary>
public sealed class ConfigFieldException : Exception
{
    public ConfigFieldException(string reason)
        : base(reason)
    {
    }
}
