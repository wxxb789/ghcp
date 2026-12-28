namespace Ghcp.Kernel.Decisions;

/// <summary>A score probability mapped back to its public level index and label.</summary>
public sealed class DecisionScoreProbability
{
    public DecisionScoreProbability(int value, string label, double probability)
    {
        Value = value;
        Label = label;
        Probability = probability;
    }

    public int Value { get; }

    public string Label { get; }

    public double Probability { get; }
}
