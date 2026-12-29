using System.Text.Json.Serialization;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.DashboardM365;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.DashboardRequests;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardContract;

[JsonSerializable(typeof(DashboardEnvelope))]
[JsonSerializable(typeof(DashboardErrorBody))]
[JsonSerializable(typeof(DashboardOverviewResponse))]
[JsonSerializable(typeof(RequestsResponse))]
[JsonSerializable(typeof(DashboardModelsResponse))]
[JsonSerializable(typeof(BehaviorResponse))]
[JsonSerializable(typeof(DashboardAccountsResponse))]
[JsonSerializable(typeof(DashboardAccountAuthenticationResponse))]
[JsonSerializable(typeof(DashboardRoutingSummaryResponse))]
[JsonSerializable(typeof(MetadataRefreshResponse))]
[JsonSerializable(typeof(DashboardM365Response))]
[JsonSerializable(typeof(DashboardM365ProbeResponse))]
[JsonSerializable(typeof(DashboardM365SignInResponse))]
[JsonSerializable(typeof(DashboardAccountsRequestSchemas.AddAccountBody))]
[JsonSerializable(typeof(DashboardAccountsRequestSchemas.BootstrapRoutingBody))]
[JsonSerializable(typeof(DashboardAccountsRequestSchemas.SetDefaultAccountBody))]
internal sealed partial class DashboardContractJsonContext : JsonSerializerContext
{
}
