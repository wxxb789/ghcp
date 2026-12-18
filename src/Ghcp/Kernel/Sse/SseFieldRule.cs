namespace Ghcp.Kernel.Sse;

/// <summary>
/// Which upstream SSE field grammar the reader applies. <see cref="Spec"/> is the SSE specification
/// (Chat's wire). <see cref="FetchEventStream"/> is the WHATWG fetch event-stream grammar used by
/// ghc-proxy's eventStream adapter (Messages' wire).
/// </summary>
public enum SseFieldRule
{
    Spec,
    FetchEventStream,
}
