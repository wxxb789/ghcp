using System.Globalization;

namespace Ghcp.Kernel.Decisions;

/// <summary>Ordered public decisions questions plus the q0.. mapping keys used by System One.</summary>
public sealed class DecisionQuestionSet
{
    public DecisionQuestionSet(IReadOnlyList<DecisionQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);
        Questions = questions;
        var keys = new string[questions.Count];
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = KeyFor(index);
        }

        Keys = keys;
    }

    public IReadOnlyList<DecisionQuestion> Questions { get; }

    public IReadOnlyList<string> Keys { get; }

    public int Count => Questions.Count;

    public static string KeyFor(int index) => "q" + index.ToString(CultureInfo.InvariantCulture);
}
