namespace Ghcp.Kernel.Decisions;

/// <summary>A public decisions answer: predicate, choice, score, box or refusal.</summary>
public sealed class DecisionAnswer
{
    public enum AnswerKind
    {
        Predicate,
        Choice,
        Score,
        Box,
        Refusal,
    }

    private DecisionAnswer(
        AnswerKind kind,
        string? name,
        double probability,
        bool choiceIsBoolean,
        bool choiceBoolean,
        string? choiceString,
        double confidence,
        double score,
        IReadOnlyList<DecisionChoiceProbability>? choiceProbabilities,
        IReadOnlyList<DecisionScoreProbability>? scoreProbabilities,
        double? boxTop,
        double? boxBottom,
        double? boxLeft,
        double? boxRight,
        double? boxConfidence)
    {
        Kind = kind;
        Name = name;
        Probability = probability;
        ChoiceIsBoolean = choiceIsBoolean;
        ChoiceBoolean = choiceBoolean;
        ChoiceString = choiceString;
        Confidence = confidence;
        Score = score;
        ChoiceProbabilities = choiceProbabilities ?? Array.Empty<DecisionChoiceProbability>();
        ScoreProbabilities = scoreProbabilities ?? Array.Empty<DecisionScoreProbability>();
        BoxTop = boxTop;
        BoxBottom = boxBottom;
        BoxLeft = boxLeft;
        BoxRight = boxRight;
        BoxConfidence = boxConfidence;
    }

    public AnswerKind Kind { get; }

    public string? Name { get; }

    public double Probability { get; }

    public bool ChoiceIsBoolean { get; }

    public bool ChoiceBoolean { get; }

    public string? ChoiceString { get; }

    public double Confidence { get; }

    public double Score { get; }

    public IReadOnlyList<DecisionChoiceProbability> ChoiceProbabilities { get; }

    public IReadOnlyList<DecisionScoreProbability> ScoreProbabilities { get; }

    public double? BoxTop { get; }

    public double? BoxBottom { get; }

    public double? BoxLeft { get; }

    public double? BoxRight { get; }

    public double? BoxConfidence { get; }

    public static DecisionAnswer ForPredicate(string? name, double probability) =>
        new(AnswerKind.Predicate, name, probability, false, false, null, 0, 0, null, null, null, null, null, null, null);

    public static DecisionAnswer ForChoice(
        string? name,
        bool choiceIsBoolean,
        bool choiceBoolean,
        string? choiceString,
        double confidence,
        IReadOnlyList<DecisionChoiceProbability> probabilities) =>
        new(AnswerKind.Choice, name, 0, choiceIsBoolean, choiceBoolean, choiceString, confidence, 0,
            probabilities, null, null, null, null, null, null);

    public static DecisionAnswer ForScore(
        string? name,
        double score,
        double confidence,
        IReadOnlyList<DecisionScoreProbability> probabilities) =>
        new(AnswerKind.Score, name, 0, false, false, null, confidence, score, null, probabilities,
            null, null, null, null, null);

    public static DecisionAnswer ForRefusal(string? name) =>
        new(AnswerKind.Refusal, name, 0, false, false, null, 0, 0, null, null, null, null, null, null, null);

    public static DecisionAnswer ForBox(
        string? name,
        double top,
        double bottom,
        double left,
        double right,
        double? confidence) =>
        new(AnswerKind.Box, name, 0, false, false, null, 0, 0, null, null, top, bottom, left, right, confidence);
}
