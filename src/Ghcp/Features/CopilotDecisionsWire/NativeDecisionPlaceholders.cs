using System.Buffers;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotDecisionsWire;

/// <summary>
/// Copilot's native /v1/decisions placeholder rules (src/translator/decisions/native.ts:33-99):
/// keep unique nonempty names; give every other question a unique qN placeholder prefixed with
/// underscores until free; map placeholders back to the original name or null.
/// </summary>
public static class NativeDecisionPlaceholders
{
    public sealed class Plan
    {
        internal Plan(IReadOnlyList<string?> names, IReadOnlyDictionary<string, string?> placeholders)
        {
            Names = names;
            Placeholders = placeholders;
        }

        /// <summary>Per question: null keeps the question's own name, otherwise the placeholder to write.</summary>
        public IReadOnlyList<string?> Names { get; }

        /// <summary>Placeholder sent upstream mapped back to the original public name, or null when omitted.</summary>
        public IReadOnlyDictionary<string, string?> Placeholders { get; }
    }

    public static Plan Build(DecisionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<DecisionQuestion> questions = request.Questions.Questions;
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (DecisionQuestion question in questions)
        {
            if (!string.IsNullOrEmpty(question.Name))
            {
                reserved.Add(question.Name);
            }
        }

        var kept = new HashSet<string>(StringComparer.Ordinal);
        var names = new string?[questions.Count];
        var placeholders = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int index = 0; index < questions.Count; index++)
        {
            string? name = questions[index].Name;
            if (!string.IsNullOrEmpty(name) && kept.Add(name))
            {
                continue;
            }

            string placeholder = "q" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            while (reserved.Contains(placeholder) || placeholders.ContainsKey(placeholder))
            {
                placeholder = "_" + placeholder;
            }

            placeholders[placeholder] = name;
            names[index] = placeholder;
        }

        return new Plan(names, placeholders);
    }

    /// <summary>Restores placeholder names in the raw response bytes, preserving every untouched lexeme.</summary>
    public static ReadOnlyMemory<byte> Restore(JsonRewriteParseResult parsed, JsonRewriteNode answersNode, Plan plan)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(answersNode);
        ArgumentNullException.ThrowIfNull(plan);
        IReadOnlyList<JsonRewriteNode> answers = answersNode.Elements ?? [];
        if (plan.Placeholders.Count == 0)
        {
            return parsed.Source;
        }

        var replacements = new List<(int Start, int End, byte[] Bytes)>();
        foreach (JsonRewriteNode answer in answers)
        {
            JsonRewriteNode? nameNode = answer.FindProperty("name");
            if (nameNode is not { Kind: JsonRewriteNodeKind.StringValue }
                || !nameNode.TryGetString(out string? name)
                || name is null
                || !plan.Placeholders.TryGetValue(name, out string? original))
            {
                continue;
            }

            byte[] bytes = original is null ? "null"u8.ToArray() : JsonRewriteNode.EncodeString(original);
            replacements.Add((nameNode.Start, nameNode.End, bytes));
        }

        if (replacements.Count == 0)
        {
            return parsed.Source;
        }

        return Splice(parsed.Source, replacements);
    }

    internal static ReadOnlyMemory<byte> Splice(
        ReadOnlyMemory<byte> source,
        List<(int Start, int End, byte[] Bytes)> replacements)
    {
        replacements.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        int total = source.Length;
        foreach ((int start, int end, byte[] bytes) in replacements)
        {
            total += bytes.Length - (end - start);
        }

        var result = new byte[total];
        int sourceIndex = 0;
        int targetIndex = 0;
        foreach ((int start, int end, byte[] bytes) in replacements)
        {
            int copy = start - sourceIndex;
            source.Span.Slice(sourceIndex, copy).CopyTo(result.AsSpan(targetIndex));
            targetIndex += copy;
            bytes.CopyTo(result, targetIndex);
            targetIndex += bytes.Length;
            sourceIndex = end;
        }

        int tail = source.Length - sourceIndex;
        source.Span.Slice(sourceIndex, tail).CopyTo(result.AsSpan(targetIndex));
        return result;
    }
}
