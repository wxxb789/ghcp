using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardAccounts;

[JsonSerializable(typeof(DashboardAccountsResponse))]
[JsonSerializable(typeof(DashboardRoutingSummaryResponse))]
[JsonSerializable(typeof(DashboardAccountAuthenticationResponse))]
[JsonSerializable(typeof(DashboardAccount))]
[JsonSerializable(typeof(AccountAuthenticationSession))]
internal sealed partial class DashboardAccountsJsonContext : JsonSerializerContext
{
}
