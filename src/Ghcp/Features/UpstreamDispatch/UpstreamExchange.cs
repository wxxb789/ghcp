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
        _abort = token.UnsafeRegister(static value => ((AdmissionLease)value!).Release(), lease);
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
            // Stop the deadline release before tearing the response down. The cancellation
            // callback releases the lease too, so an in-flight deadline would otherwise hand the
            // admission slot to a queued request while this upstream connection still drains.
            _abort.Dispose();
            Response.Dispose();
        }
        finally
        {
            _lease.Release();
            _ownedTimeout?.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
