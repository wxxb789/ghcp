namespace Ghcp.Features.GhcpConfiguration;

public sealed class ConfigFileStoreException : Exception
{
    public ConfigFileStoreException(string message)
        : base(message)
    {
    }

    public ConfigFileStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
