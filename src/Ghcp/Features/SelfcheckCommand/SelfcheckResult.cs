using System.Text.Json.Serialization;

namespace Ghcp.Features.SelfcheckCommand;

/// <summary>The reference <c>selfcheck --json</c> document: tokenizer probes, runtime probes, and the totals.</summary>
public sealed record SelfcheckResult(
    bool Ok,
    IReadOnlyList<SelfcheckResult.TokenProbe> Probes,
    IReadOnlyList<SelfcheckResult.RuntimeProbe> RuntimeProbes,
    int FailedCount)
{
    public sealed record TokenProbe(
        string Encoding,
        bool Ok,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? TokenCount = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null);

    public sealed record RuntimeProbe(
        string Name,
        bool Ok,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null);
}
