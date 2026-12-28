using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelsHandler
{
    private readonly AccountRuntimeAccessor _runtimes;
    private readonly AccountRegistryAccessor _accounts;
    private readonly bool _responsesChatCompletionsFallback;
    private readonly TimeProvider _timeProvider;

    public DashboardModelsHandler(
        AccountRuntimeAccessor runtimes,
        AccountRegistryAccessor accounts,
        bool responsesChatCompletionsFallback,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(accounts);
        _runtimes = runtimes;
        _accounts = accounts;
        _responsesChatCompletionsFallback = responsesChatCompletionsFallback;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public (DashboardModelCatalog? Catalog, string? UnknownTarget) Build(string? requestedTarget)
    {
        AccountRuntime current = _runtimes.Current;
        AccountSnapshot snapshot = _accounts.Snapshot();
        bool attached = _accounts.Current is not null;
        string? targetName = string.IsNullOrEmpty(requestedTarget) ? null : requestedTarget;
        AccountRuntime selected;
        string? selectedHostname;
        if (targetName is null || string.Equals(targetName, current.Name, StringComparison.Ordinal))
        {
            selected = current;
            selectedHostname = attached
                ? snapshot.Accounts.FirstOrDefault(entry => entry.Runtime == current)?.Hostname
                : null;
        }
        else
        {
            AccountSnapshotEntry? entry = attached
                ? snapshot.Accounts.FirstOrDefault(candidate => string.Equals(candidate.Name, targetName, StringComparison.Ordinal))
                : null;
            if (entry is null)
            {
                return (null, targetName);
            }

            selected = entry.Runtime;
            selectedHostname = entry.Hostname;
        }

        List<DashboardTargetProjection> targets = attached
            ? snapshot.Accounts
                .Select(static entry => new DashboardTargetProjection
                {
                    Name = entry.Name,
                    Hostname = entry.Hostname,
                    Upstream = entry.Runtime.TargetKind == AccountTargetKind.M365 ? "m365" : "github",
                    IsDefault = entry.IsDefault,
                })
                .ToList()
            : [];
        List<DashboardModel> models;
        using (_runtimes.Bind(selected))
        {
            models = (selected.Catalog.Models ?? [])
                .Select(model => DashboardModelProjection.Project(model, _responsesChatCompletionsFallback))
                .ToList();
        }

        return (new DashboardModelCatalog
        {
            Target = new DashboardSelectedTarget
            {
                Name = selected.Name,
                Hostname = selectedHostname,
                Upstream = selected.TargetKind == AccountTargetKind.M365 ? "m365" : "github",
                Current = ReferenceEquals(selected, current) || string.Equals(selected.Name, current.Name, StringComparison.Ordinal),
            },
            Targets = targets,
            Models = models,
        }, null);
    }

    public DashboardModelsResponse ToResponse(DashboardModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new DashboardModelsResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            Target = catalog.Target,
            Targets = catalog.Targets,
            Models = catalog.Models,
        };
    }
}
