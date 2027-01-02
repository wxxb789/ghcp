using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    /// <summary>
    /// A container below this size is walked instead of probed: the candidate-token scan costs about
    /// what the frame walk does, so the probe only pays for the payload-scaled containers.
    /// </summary>
    private const int MinimumProbeLength = 256;

    private const int MaximumProbePropertyLength = 64;

    /// <summary>
    /// True when no op in <c>[start, end)</c> can change a byte inside <paramref name="value"/>, so the
    /// bytes can be copied from the source instead of re-emitted frame by frame. Every op family proves
    /// a necessity condition of its own change on the raw bytes (a marker text, the property name it
    /// removes or projects, the type value it filters); an op that can insert a property, or whose
    /// change has no cheap raw proof, keeps the walk.
    /// </summary>
    private bool SubtreeCannotChange(ReadOnlyMemory<byte> value, JsonTokenType kind, int depth, int start, int end)
    {
        if (value.Length < MinimumProbeLength || kind is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
        {
            return false;
        }

        ReadOnlySpan<byte> span = value.Span;
        for (int index = start; index < end; index++)
        {
            JsonRewriteOp op = _ops[index];
            if (!IsBodyOp(op))
            {
                continue;
            }

            int length = op.Path.Segments.Length;
            if (length < depth || !PrefixMatches(op, depth))
            {
                continue;
            }

            if (length == depth)
            {
                // Only an array-removal op is inert on a value that is not an array; every other
                // value-targeting op is applied by the walk.
                if (op.Kind == JsonRewriteOpKind.RemoveArrayElementsWhere && kind != JsonTokenType.StartArray)
                {
                    continue;
                }

                return false;
            }

            if (OpMayChangeInside(op, span))
            {
                return false;
            }
        }

        return true;
    }

    private static bool OpMayChangeInside(JsonRewriteOp op, ReadOnlySpan<byte> span)
    {
        switch (op.Kind)
        {
            case JsonRewriteOpKind.SetAtPath:
                // A set can insert the property, so a missing token proves nothing.
                return true;
            case JsonRewriteOpKind.RewriteString:
                if (op.Transform != JsonStringTransform.SubagentMarkerStrip
                    || (op.When != JsonPatchPredicate.None && !JsonRewritePredicates.IsFactsMarked(op.When)))
                {
                    // An unknown transform, or a predicate the streaming arm rejects, must reach the
                    // walk unchanged; the scan may only narrow a strip the facts do not further gate.
                    return true;
                }

                return MayContainMarker(span);
            case JsonRewriteOpKind.ProjectObject:
                if (op.When is not (JsonPatchPredicate.None or JsonPatchPredicate.MessagesCacheControlExtraKeys))
                {
                    return true;
                }

                return MayContainProperty(span, op.Path.Segments);
            case JsonRewriteOpKind.RemoveArrayElementsWhere:
                return MayContainProperty(span, op.Path.Segments)
                    && ArrayPredicateMayMatch(span, op.Predicate);
            case JsonRewriteOpKind.ReplaceSubtree:
                return op.Producer != JsonSubtreeProducer.MessagesSearchResultFlatten
                    || MayContainToken(span, "\"search_result\""u8);
            default:
                return MayContainProperty(span, op.Path.Segments);
        }
    }

    /// <summary>
    /// True when the op's final property name may be present in <paramref name="span"/>. Only the last
    /// segment matters: every other segment is a further prefix of the same path, so the last name is
    /// the necessary condition for the target to exist. A name with any character outside
    /// <c>[A-Za-z0-9_-]</c> always takes the walk: <c>\/ \" \\</c> and control characters are escaped
    /// in the source, so a literal scan cannot see them and the token would not be a necessity
    /// condition.
    /// </summary>
    private static bool MayContainProperty(ReadOnlySpan<byte> span, JsonPathSegment[] segments)
    {
        JsonPathSegment last = segments[^1];
        if (last.IsArray || last.Property is not { } name || name.Length > MaximumProbePropertyLength)
        {
            return true;
        }

        Span<byte> token = stackalloc byte[name.Length + 2];
        token[0] = (byte)'"';
        token[^1] = (byte)'"';
        for (int index = 0; index < name.Length; index++)
        {
            char character = name[index];
            if (!IsProbeSafeNameCharacter(character))
            {
                return true;
            }

            token[index + 1] = (byte)character;
        }

        return MayContainToken(span, token);
    }

    private static bool IsProbeSafeNameCharacter(char character) =>
        character is >= 'a' and <= 'z'
            or >= 'A' and <= 'Z'
            or >= '0' and <= '9'
            or '-' or '_';

    /// <summary>
    /// True when <paramref name="token"/> may be present in <paramref name="span"/>. A token spelled
    /// with <c>\uXXXX</c> escapes is invisible to a literal scan, so any <c>\u</c> in the span keeps
    /// the answer open. No other JSON escape produces an ASCII letter, digit or underscore.
    /// </summary>
    private static bool MayContainToken(ReadOnlySpan<byte> span, ReadOnlySpan<byte> token) =>
        span.IndexOf(token) >= 0 || span.IndexOf("\\u"u8) >= 0;

    // Conservative on containers: skipping or walking one decides whether its whitespace survives, so
    // narrowing this would change forwarded bytes. String tokens use JsonStringProbe.MayContainMarker.
    private static bool MayContainMarker(ReadOnlySpan<byte> span) =>
        MayContainToken(span, SubagentMarkerText.PrefixUtf8);

    /// <summary>
    /// True when a marker-emptied or placeholder-thinking filter can remove an element of the array this
    /// op targets.
    /// </summary>
    private static bool ArrayPredicateMayMatch(ReadOnlySpan<byte> span, JsonPatchPredicate predicate)
    {
        switch (predicate)
        {
            case JsonPatchPredicate.SubagentMarkerEmptied:
                return ElementMayBeEmptied(span);
            case JsonPatchPredicate.MessagesPlaceholderThinking:
                return MayContainToken(span, "\"thinking\""u8);
            default:
                return true;
        }
    }

    /// <summary>
    /// True when an element of <paramref name="span"/> may be emptied by the marker strip: its text (or
    /// whole value) was already empty, or a marker was removed from it.
    /// </summary>
    private static bool ElementMayBeEmptied(ReadOnlySpan<byte> span) =>
        MayContainMarker(span)
        || span.IndexOf("\"\""u8) >= 0
        || span.IndexOf("null"u8) >= 0
        || ContainsEmptyArray(span);

    /// <summary>
    /// True when <paramref name="predicate"/> may remove an element whose raw bytes are
    /// <paramref name="span"/>; the predicates without a raw necessity condition always answer true.
    /// </summary>
    private static bool ElementMayBeRemoved(JsonPatchPredicate predicate, ReadOnlySpan<byte> span) =>
        predicate switch
        {
            JsonPatchPredicate.SubagentMarkerEmptied => ElementMayBeEmptied(span),
            JsonPatchPredicate.MessagesPlaceholderThinking => MayContainToken(span, "\"thinking\""u8),
            _ => true,
        };

    private static bool ContainsEmptyArray(ReadOnlySpan<byte> span)
    {
        int position = 0;
        while (position < span.Length)
        {
            int open = span[position..].IndexOf((byte)'[');
            if (open < 0)
            {
                return false;
            }

            int next = position + open + 1;
            while (next < span.Length && IsWhitespace(span[next]))
            {
                next++;
            }

            if (next < span.Length && span[next] == (byte)']')
            {
                return true;
            }

            position = position + open + 1;
        }

        return false;
    }
}
