using System.Text.Json.Serialization;

namespace Ghcp.Kernel.DashboardWire;

/// <summary>The shared Dashboard JSON envelope: <c>schemaVersion</c> plus <c>generatedAt</c>.</summary>
public class DashboardEnvelope
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("generatedAt")]
    public string GeneratedAt { get; init; } = string.Empty;

    public static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public static string? FormatTimestamp(DateTimeOffset? timestamp) =>
        timestamp is { } value ? FormatTimestamp(value) : null;
}
