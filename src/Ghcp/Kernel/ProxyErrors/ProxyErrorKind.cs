namespace Ghcp.Kernel.ProxyErrors;

public enum ProxyErrorKind
{
    InvalidRequest,
    LocalRefusal,
    MisdirectedHost,
    NotFound,
    QueueFull,
    LocalCapacity,
    RateLimited,
    ApprovalRejected,
    Timeout,
    TranslationFailure,
    UpstreamError,
    Internal,
}
