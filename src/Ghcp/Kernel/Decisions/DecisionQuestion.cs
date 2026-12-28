namespace Ghcp.Kernel.Decisions;

/// <summary>A public decisions predicate, choice or score question.</summary>
public sealed class DecisionQuestion
{
    public enum QuestionKind
    {
        Predicate,
        Choice,
        Score,
    }

    public DecisionQuestion(
        QuestionKind kind,
        string? name,
        string? instructionsText,
        IReadOnlyList<DecisionInstructionPart>? instructionParts,
        IReadOnlyList<DecisionChoiceOption>? choices = null,
        IReadOnlyList<DecisionLevel>? levels = null)
    {
        Kind = kind;
        Name = name;
        InstructionsText = instructionsText;
        InstructionParts = instructionParts;
        Choices = choices ?? Array.Empty<DecisionChoiceOption>();
        Levels = levels ?? Array.Empty<DecisionLevel>();
    }

    public QuestionKind Kind { get; }

    public string? Name { get; }

    public string? InstructionsText { get; }

    public IReadOnlyList<DecisionInstructionPart>? InstructionParts { get; }

    public IReadOnlyList<DecisionChoiceOption> Choices { get; }

    public IReadOnlyList<DecisionLevel> Levels { get; }
}
