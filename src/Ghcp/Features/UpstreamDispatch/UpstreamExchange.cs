using Ghcp.Features.UpstreamAdmission;

namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamExchange : IDisposable, IAsyncDisposable
{
    private readonly AdmissionLease _lease;
    private readonly CancellationTokenRegistration _abort;
    private readonly UpstreamTimeoutPolicy? _ownedTimeout;
    private int _disposed;

    internal UpstreamExchange(
        HttpResponseMessage response,
        AdmissionLease lease,
        UpstreamTimeoutPolicy? ownedTimeout,
        CancellationToken token)
    {
        response.Content = new AdmissionHttpContent(response.Content, lease);
        Response = response;
        Token = token;
        _lease = lease;
        _ownedTimeout = ownedTimeout;
        _abort = token.UnsafeRegister(static value => ((UpstreamExchange)value!).AbortResponse(), this);
    }

    public HttpResponseMessage Response { get; }

    public CancellationToken Token { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            // Teardown order: stop the deadline callback, tear the upstream response down, and
            // only then hand the admission slot to a queued request. Releasing first would admit
            // a request while this upstream connection still drains.
            _abort.Dispose();
            Response.Dispose();
        }
        finally
        {
            _lease.Release();
            _ownedTimeout?.Dispose();
        }
    }

    /// <summary>
    /// Ends the upstream connection as soon as the deadline or the client cancellation fires, and
    /// only then returns the admission slot — never while this connection still drains.
    /// </summary>
    private void AbortResponse()
    {
        Response.Dispose();
        _lease.Release();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
