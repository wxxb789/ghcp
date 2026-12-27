using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardRequests;

public sealed class DashboardRequestsHandler
{
    private readonly RequestActivityStore _store;
    private readonly TimeProvider _timeProvider;

    public DashboardRequestsHandler(RequestActivityStore store, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public RequestsResponse Build()
    {
        RequestActivitySnapshot snapshot = _store.Snapshot();
        var effectCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string key in snapshot.EffectCounts.Keys.Order(StringComparer.Ordinal))
        {
            effectCounts[key] = snapshot.EffectCounts[key];
        }

        return new RequestsResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            Capacity = _store.Capacity,
            Active = snapshot.Active,
            Recent = snapshot.Recent,
            Totals = snapshot.Totals,
            EffectCounts = effectCounts,
        };
    }
}
