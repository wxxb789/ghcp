using Ghcp.Kernel.Wire;

namespace Ghcp.Features.RequestActivity;

/// <summary>Request-scoped recorder helpers used by the runner and handlers.</summary>
public sealed class RequestActivityRecorder
{
    private readonly RequestActivityStore _store;

    internal RequestActivityRecorder(
        RequestActivityStore store,
        string requestId,
        string? callerRequestId,
        string? accountName)
    {
        _store = store;
        RequestId = requestId;
        CallerRequestId = callerRequestId;
        AccountName = accountName;
    }

    public string RequestId { get; }

    public string? CallerRequestId { get; }

    public string? AccountName { get; }

    public void RecordRequestedModel(string model) => _store.RecordRequestedModel(RequestId, model);

    public void RecordModelMapping(ObservedModelMapping mapping) => _store.RecordModelMapping(RequestId, mapping);

    public void RecordStrategy(string strategy) => _store.RecordStrategy(RequestId, strategy);

    public void RecordPath(ObservedRequestPath path) => _store.RecordPath(RequestId, path);

    public void RecordEffect(string rawEffect)
    {
        if (RequestEffectNormalizer.TryNormalize(rawEffect, out string? id, out int count) && id is not null)
        {
            _store.RecordEffect(RequestId, id, count);
        }
    }

    public void RecordEffects(IEnumerable<string> rawEffects)
    {
        foreach ((string id, int count) in RequestEffectNormalizer.NormalizeAll(rawEffects))
        {
            _store.RecordEffect(RequestId, id, count);
        }
    }

    public void BeginEffectBuffer() => _store.BeginEffectBuffer(RequestId);

    public void CommitEffectBuffer() => _store.CommitEffectBuffer(RequestId);

    public void DiscardEffectBuffer() => _store.DiscardEffectBuffer(RequestId);

    public void RecordError(string summary) => _store.RecordError(RequestId, summary);

    public void RecordTerminal(PatchTerminal terminal)
    {
        if (terminal == PatchTerminal.ResponseFailed)
        {
            _store.RecordError(RequestId, "Upstream HTTP 200 (response_failed)");
        }
        else if (terminal == PatchTerminal.ResponseStreamEof)
        {
            _store.RecordError(RequestId, "Upstream HTTP 200 (response_stream_eof)");
        }
    }

    public void MarkStreaming() => _store.MarkStreaming(RequestId);

    public void MarkStreamOwned() => _store.MarkStreamOwned(RequestId);

    public void MarkAborted() => _store.MarkAborted(RequestId);
}
