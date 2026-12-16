namespace Ghcp.Platform;

public sealed class M365BrokerToken(string value, DateTimeOffset expiresAt, string? servingBackend = null)
{
    public string Value { get; } = value;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
    public string? ServingBackend { get; } = servingBackend;
}
