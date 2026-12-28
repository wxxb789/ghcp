namespace Ghcp.Kernel.Decisions;

/// <summary>A choice probability mapped back to its original string or boolean value.</summary>
public sealed class DecisionChoiceProbability
{
    public DecisionChoiceProbability(bool isBoolean, bool booleanValue, string? stringValue, double probability)
    {
        IsBoolean = isBoolean;
        BooleanValue = booleanValue;
        StringValue = stringValue;
        Probability = probability;
    }

    public bool IsBoolean { get; }

    public bool BooleanValue { get; }

    public string? StringValue { get; }

    public double Probability { get; }
}
