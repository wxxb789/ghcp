using Ghcp.Kernel.UpstreamCredentials;
using CatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;

namespace Ghcp.Features.M365Target;

/// <summary>
/// Single-flight target initialization: acquire the broker token, load the selected endpoint catalog,
/// publish ready state. Broker and catalog failures become bounded unavailable state instead of crashing.
/// </summary>
public sealed class M365TargetInitializer
{
    private readonly Credential _credential;
    private readonly M365TargetState _state;
    private readonly CatalogCache _catalog;
    private readonly object _sync = new();
    private Task? _pending;

    public M365TargetInitializer(Credential credential, M365TargetState state, CatalogCache catalog)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(catalog);
        _credential = credential;
        _state = state;
        _catalog = catalog;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_sync)
        {
            if (_pending is { } pending)
            {
                task = pending;
            }
            else
            {
                // RunAsync may complete synchronously (broker failures are completed ValueTasks); its
                // finally block then sees _pending still null. Never cache a completed task: only an
                // in-flight run is shared, and the next caller retries after completion.
                task = RunAsync(CancellationToken.None);
                _pending = task.IsCompleted ? null : task;
            }
        }

        await task.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                await _credential.GetBearerAsync(cancellationToken);
            }
            catch (UpstreamTargetUnavailableException ex)
            {
                _catalog.Publish(M365CatalogFallbacks.Models);
                _state.MarkUnavailable(ex.Cause);
                return;
            }

            try
            {
                await _catalog.InitializeAsync(cancellationToken);
                _state.MarkReady(_catalog.Models);
            }
            catch (M365CatalogAccessDeniedException ex)
            {
                _catalog.Publish(M365CatalogFallbacks.Models);
                _state.MarkUnavailable(ex.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                _catalog.Publish(M365CatalogFallbacks.Models);
                _state.MarkReady(_catalog.Models);
            }
        }
        finally
        {
            lock (_sync)
            {
                // Only this run can own _pending: a new run starts only after this clears it.
                // Synchronous completion reaches here before InitializeAsync stores the task.
                _pending = null;
            }
        }
    }
}
