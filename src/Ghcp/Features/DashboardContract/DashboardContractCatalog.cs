using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.DashboardM365;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.DashboardRequests;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardContract;

/// <summary>
/// Pins the exact eleven dashboard JSON Schema snapshots: the 0016a/0016b response types, the 0016c
/// refresh and the 0020 M365 panel state (probe and sign-in responses travel in its <c>$defs</c>).
/// </summary>
public static class DashboardContractCatalog
{
    public static IReadOnlyList<DashboardContractEntry> Entries { get; } =
    [
        new DashboardContractEntry
        {
            FileName = "dashboard-envelope.schema.json",
            RootType = typeof(DashboardEnvelope),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-error.schema.json",
            RootType = typeof(DashboardErrorBody),
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-overview.schema.json",
            RootType = typeof(DashboardOverviewResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-requests.schema.json",
            RootType = typeof(RequestsResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-models.schema.json",
            RootType = typeof(DashboardModelsResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-behavior.schema.json",
            RootType = typeof(BehaviorResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-accounts.schema.json",
            RootType = typeof(DashboardAccountsResponse),
            RequiresEnvelope = true,
            RequestBodyTypes =
            [
                typeof(DashboardAccountsRequestSchemas.AddAccountBody),
                typeof(DashboardAccountsRequestSchemas.BootstrapRoutingBody),
                typeof(DashboardAccountsRequestSchemas.SetDefaultAccountBody),
            ],
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-account-authentication.schema.json",
            RootType = typeof(DashboardAccountAuthenticationResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-account-routing.schema.json",
            RootType = typeof(DashboardRoutingSummaryResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-metadata-refresh.schema.json",
            RootType = typeof(MetadataRefreshResponse),
            RequiresEnvelope = true,
        },
        new DashboardContractEntry
        {
            FileName = "dashboard-m365.schema.json",
            RootType = typeof(DashboardM365Response),
            RequiresEnvelope = true,
            RequestBodyTypes =
            [
                typeof(DashboardM365ProbeResponse),
                typeof(DashboardM365SignInResponse),
            ],
        },
    ];
}
