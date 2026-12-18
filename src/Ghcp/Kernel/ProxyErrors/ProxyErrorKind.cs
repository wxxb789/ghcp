namespace Ghcp.Kernel.ProxyErrors;

public enum ProxyErrorKind
{
    InvalidRequest,
    LocalRefusal,
    MisdirectedHost,
    NotFound,
    QueueFull,
    Timeout,
    TranslationFailure,
    UpstreamError,
    Internal,
}
