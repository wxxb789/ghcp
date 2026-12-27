using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>The public device-authorization instructions (never the device code).</summary>
public sealed record AccountDeviceAuthorization(
    [property: JsonPropertyName("expiresAt")] string ExpiresAt,
    [property: JsonPropertyName("pollIntervalSeconds")] int PollIntervalSeconds,
    [property: JsonPropertyName("userCode")] string UserCode,
    [property: JsonPropertyName("verificationUri")] string VerificationUri);
