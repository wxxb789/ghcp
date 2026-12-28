using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Platform;
using CatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;

namespace Ghcp.Features.M365Target;

/// <summary>
/// One M365 route target: selected endpoint, broker credential, target-neutral catalog and bounded
/// availability state. The bearer wrapper records acquisition failures on the target before rethrowing.
/// </summary>
public sealed class M365Target : IUpstreamBearerSource, IAsyncDisposable
{
    private readonly Credential _credential;
    private readonly M365TargetInitializer _initializer;

    public M365Target(Credential credential, Uri endpoint, UpstreamDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (!endpoint.IsAbsoluteUri)
        {
            throw new ArgumentException("M365 endpoint must be absolute.", nameof(endpoint));
        }

        _credential = credential;
        _credential.SetEndpoint(endpoint);
        Endpoint = endpoint;
        State = new M365TargetState();
        Catalog = new CatalogCache(dispatcher, this, new M365Catalog());
        _initializer = new M365TargetInitializer(credential, State, Catalog);
    }

    public Uri Endpoint { get; }

    public M365TargetState State { get; }

    public CatalogCache Catalog { get; }

    public Uri ApiBase => _credential.ApiBase;

    public string? CurrentToken => _credential.CurrentToken;

    public M365BrokerOptions Options => _credential.Options;

    public string? Username => _credential.Username ?? State.Username;

    public string? Tenant => _credential.Tenant ?? State.Tenant;

    public DateTimeOffset? TokenExpiresAt => _credential.TokenExpiresAt ?? State.TokenExpiresAt;

    public string? LastServingBackend => _credential.LastServingBackend ?? State.ServingBackend;

    public IReadOnlyList<CopilotModel>? Models => Catalog.Models ?? State.Models;

    public M365BackendInstallState GetInstallState() => _credential.GetInstallState();

    public void UpdateOptions(M365BrokerOptions replacement) => _credential.UpdateOptions(replacement);

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _initializer.InitializeAsync(cancellationToken);
        SyncState();
    }

    public async ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken)
    {
        try
        {
            UpstreamBearer bearer = await _credential.GetBearerAsync(cancellationToken);
            SyncState();
            return bearer;
        }
        catch (UpstreamTargetUnavailableException ex)
        {
            if (Catalog.Models is null)
            {
                Catalog.Publish(M365CatalogFallbacks.Models);
            }

            State.MarkUnavailable(ex.Cause);
            SyncState();
            throw;
        }
    }

    private void SyncState()
    {
        State.RecordIdentity(
            _credential.Username,
            _credential.Tenant,
            _credential.TokenExpiresAt,
            _credential.LastServingBackend);
        if (!ReferenceEquals(State.Models, Catalog.Models))
        {
            State.RecordModels(Catalog.Models);
        }
    }

    public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
        _credential.RefreshAfterUnauthorizedAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        _credential.Dispose();
        return ValueTask.CompletedTask;
    }
}
