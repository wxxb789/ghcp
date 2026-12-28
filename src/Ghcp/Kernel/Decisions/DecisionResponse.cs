namespace Ghcp.Kernel.Decisions;

/// <summary>A validated public Decisions response.</summary>
public sealed class DecisionResponse
{
    public DecisionResponse(string model, IReadOnlyList<DecisionAnswer> answers, DecisionUsage usage)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(usage);
        Model = model;
        Answers = answers;
        Usage = usage;
    }

    public string Model { get; }

    public IReadOnlyList<DecisionAnswer> Answers { get; }

    public DecisionUsage Usage { get; }
}
