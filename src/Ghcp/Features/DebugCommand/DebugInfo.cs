using System.Text.Json.Serialization;

namespace Ghcp.Features.DebugCommand;

/// <summary>
/// The <c>debug --json</c> document. Property order is declaration order; nullable fields are omitted
/// when absent, matching the reference <c>DebugInfo</c>.
/// </summary>
public sealed record DebugInfo(
    string Version,
    DebugInfo.RuntimeInfo Runtime,
    DebugInfo.PathInfo Paths,
    bool ConfigExists,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CredentialError,
    bool CredentialMigrationPending,
    bool TokenExists,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GheDomain,
    DebugInfo.M365Info M365)
{
    public sealed record RuntimeInfo(string Name, string Version, string Rid);

    public sealed record PathInfo(
        [property: JsonPropertyName("APP_DIR")] string AppDirectory,
        [property: JsonPropertyName("CONFIG_PATH")] string ConfigPath,
        [property: JsonPropertyName("CREDENTIALS_PATH")] string CredentialsPath);

    public sealed record M365Info(
        IReadOnlyList<string> ConfiguredOrder,
        string? LastServingBackend,
        IReadOnlyList<M365Backend> Backends);

    public sealed record M365Backend(string Name, string Availability, string? PinnedVersion, M365Install Install, string? Cause);

    public sealed record M365Install(string Kind, string? Path, string? Version, bool? Verified, string? Cause);
}
