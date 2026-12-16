namespace Ghcp.Features.GhcProxyImport;

public sealed class GhcProxyImportException : Exception
{
    public GhcProxyImportException(string message)
        : base(message)
    {
    }

    public GhcProxyImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
