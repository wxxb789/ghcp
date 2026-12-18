namespace Ghcp.Kernel.ProxyErrors;

public sealed class ProxyErrorException : Exception
{
    public ProxyErrorException(ProxyError error)
        : base(error.Message)
    {
        Error = error;
    }

    public ProxyError Error { get; }
}
