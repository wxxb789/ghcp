using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

/// <summary>
/// ghc-proxy's System One -> Decisions response mapping (src/translator/decisions/systemone-to-openai.ts:81-230).
/// </summary>
public static class DecisionResponseMap
{
    public static DecisionResponse Translate(
        DecisionRequestMap.TranslationResult translation,
        ReadOnlyMemory<byte> upstreamBody)
    {
        ArgumentNullException.ThrowIfNull(translation);
        JsonRewriteNode root = DecisionResponseValidator.ParseAndValidate(upstreamBody, translation.Questions);
        JsonRewriteNode answersNode = root.FindProperty("answers")!;
        var answers = new List<DecisionAnswer>(translation.Questions.Count);
        for (int index = 0; index < translation.Questions.Count; index++)
        {
            DecisionRequestMap.QuestionMapping mapping = translation.Questions[index];
            JsonRewriteNode? answer = FindProperty(answersNode, mapping.Key);
            if (answer is null)
            {
                throw Invalid($"Upstream decisions response is missing the answer for questions[{index}].");
            }

            answers.Add(TranslateAnswer(answer, mapping, index));
        }

        string model = ReadString(root.FindProperty("model"))!;
        return new DecisionResponse(model, answers, TranslateUsage(root.FindProperty("usage")!));
    }

    private static DecisionAnswer TranslateAnswer(
        JsonRewriteNode answer,
        DecisionRequestMap.QuestionMapping mapping,
        int questionIndex)
    {
        string type = ReadString(answer.FindProperty("type"))!;
        if (type == "refusal")
        {
            return DecisionAnswer.ForRefusal(mapping.Name);
        }

        return mapping.Kind switch
        {
            DecisionQuestion.QuestionKind.Predicate => TranslatePredicateAnswer(answer, mapping, questionIndex),
            DecisionQuestion.QuestionKind.Choice => TranslateChoiceAnswer(answer, mapping, questionIndex),
            _ => TranslateScoreAnswer(answer, mapping, questionIndex),
        };
    }

    private static DecisionAnswer TranslatePredicateAnswer(
        JsonRewriteNode answer,
        DecisionRequestMap.QuestionMapping mapping,
        int questionIndex)
    {
        if (ReadString(answer.FindProperty("type")) != "noul")
        {
            throw Invalid($"Upstream answer for questions[{questionIndex}] is not a predicate answer.");
        }

        return DecisionAnswer.ForPredicate(mapping.Name, ReadNumber(answer.FindProperty("noul")));
    }

    private static DecisionAnswer TranslateChoiceAnswer(
        JsonRewriteNode answer,
        DecisionRequestMap.QuestionMapping mapping,
        int questionIndex)
    {
        if (ReadString(answer.FindProperty("type")) != "choice")
        {
            throw Invalid($"Upstream answer for questions[{questionIndex}] is not a choice answer.");
        }

        JsonRewriteNode probabilitiesNode = answer.FindProperty("probabilities")!;
        List<string> keys = mapping.ChoiceValues.Select(static choice => choice.Key).ToList();
        List<string> answeredKeys = DecisionResponseValidator.DistinctKeys(probabilitiesNode);
        if (answeredKeys.Count != keys.Count
            || answeredKeys.Any(key => !keys.Contains(key, StringComparer.Ordinal))
            || keys.Any(key => !answeredKeys.Contains(key, StringComparer.Ordinal)))
        {
            throw Invalid($"Upstream choice answer for {mapping.Key} has mismatched probabilities.");
        }

        string selectedKey = ReadString(answer.FindProperty("choice"))!;
        DecisionRequestMap.ChoiceMapping? selected = mapping.ChoiceValues
            .FirstOrDefault(choice => string.Equals(choice.Key, selectedKey, StringComparison.Ordinal));
        if (selected is null)
        {
            throw Invalid($"Upstream choice answer for {mapping.Key} selected an unknown choice.");
        }

        double confidence = ReadNumber(answer.FindProperty("confidence"));
        var probabilities = new List<DecisionChoiceProbability>(mapping.ChoiceValues.Count);
        foreach (DecisionRequestMap.ChoiceMapping choice in mapping.ChoiceValues)
        {
            probabilities.Add(new DecisionChoiceProbability(
                choice.IsBoolean,
                choice.BooleanValue,
                choice.StringValue,
                ReadNumber(FindProperty(probabilitiesNode, choice.Key)!)));
        }

        return DecisionAnswer.ForChoice(
            mapping.Name,
            selected.IsBoolean,
            selected.BooleanValue,
            selected.StringValue,
            confidence,
            probabilities);
    }

    private static DecisionAnswer TranslateScoreAnswer(
        JsonRewriteNode answer,
        DecisionRequestMap.QuestionMapping mapping,
        int questionIndex)
    {
        if (ReadString(answer.FindProperty("type")) != "score")
        {
            throw Invalid($"Upstream answer for questions[{questionIndex}] is not a score answer.");
        }

        JsonRewriteNode probabilitiesNode = answer.FindProperty("probabilities")!;
        List<string> expectedKeys = mapping.ScoreLabels
            .Select((_, index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        List<string> answeredKeys = DecisionResponseValidator.DistinctKeys(probabilitiesNode);
        if (answeredKeys.Count != expectedKeys.Count
            || answeredKeys.Any(key => !expectedKeys.Contains(key, StringComparer.Ordinal)))
        {
            throw Invalid($"Upstream score answer for questions[{questionIndex}] has mismatched probabilities.");
        }

        double score = ReadNumber(answer.FindProperty("score"));
        double confidence = ReadNumber(answer.FindProperty("confidence"));
        var probabilities = new List<DecisionScoreProbability>(mapping.ScoreLabels.Count);
        for (int index = 0; index < mapping.ScoreLabels.Count; index++)
        {
            probabilities.Add(new DecisionScoreProbability(
                index,
                mapping.ScoreLabels[index],
                ReadNumber(FindProperty(probabilitiesNode, expectedKeys[index])!)));
        }

        return DecisionAnswer.ForScore(mapping.Name, score, confidence, probabilities);
    }

    private static DecisionUsage TranslateUsage(JsonRewriteNode usage)
    {
        return new DecisionUsage(
            ReadCount(usage.FindProperty("input_tokens")),
            ReadCount(usage.FindProperty("output_tokens")),
            ReadOptionalCount(usage.FindProperty("cached_tokens")),
            ReadOptionalCount(usage.FindProperty("cache_write_tokens")),
            ReadOptionalCount(usage.FindProperty("reasoning_tokens")));
    }

    private static long ReadOptionalCount(JsonRewriteNode? node) =>
        node is null ? 0 : ReadCount(node);

    private static long ReadCount(JsonRewriteNode? node)
    {
        double value = ReadNumber(node);
        return checked((long)value);
    }

    private static double ReadNumber(JsonRewriteNode? node)
    {
        if (node is null || !node.TryGetNumber(out double value))
        {
            throw Invalid("Upstream decisions response has an invalid shape.");
        }

        return value;
    }

    private static string? ReadString(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? value) ? value : null;

    private static JsonRewriteNode? FindProperty(JsonRewriteNode node, string name)
    {
        JsonRewriteNode? found = null;
        foreach (JsonRewriteProperty property in node.Properties ?? [])
        {
            if (string.Equals(property.Name, name, StringComparison.Ordinal))
            {
                found = property.Value;
            }
        }

        return found;
    }

    private static ProxyErrorException Invalid(string message) =>
        DecisionResponseValidator.Failure(message);
}
