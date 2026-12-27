namespace Ghcp.Features.RequestCorrelation;

public sealed class RequestCorrelationAccessor
{
    private readonly AsyncLocal<RequestCorrelation?> _current = new();

    public RequestCorrelation? Current => _current.Value;

    public IDisposable Bind(RequestCorrelation correlation)
    {
        ArgumentNullException.ThrowIfNull(correlation);
        RequestCorrelation? previous = _current.Value;
        _current.Value = correlation;
        return new CorrelationScope(_current, previous);
    }

    private sealed class CorrelationScope(AsyncLocal<RequestCorrelation?> current, RequestCorrelation? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}
