namespace Ghcp.Platform;

public sealed class M365BrokerToken(
    string value,
    DateTimeOffset expiresAt,
    string? servingBackend = null,
    string? username = null,
    string? homeAccountId = null,
    string? tenant = null,
    string? environment = null)
{
    public string Value { get; } = value;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
    public string? ServingBackend { get; } = servingBackend;
    public string? Username { get; } = username;
    public string? HomeAccountId { get; } = homeAccountId;
    public string? Tenant { get; } = tenant;
    public string? Environment { get; } = environment;
}
