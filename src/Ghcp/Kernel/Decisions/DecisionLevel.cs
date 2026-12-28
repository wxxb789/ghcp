namespace Ghcp.Kernel.Decisions;

/// <summary>A public decisions score level: label plus optional description.</summary>
public sealed class DecisionLevel
{
    public DecisionLevel(string label, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        Label = label;
        Description = description;
    }

    public string Label { get; }

    public string? Description { get; }
}
