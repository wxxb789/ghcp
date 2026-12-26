namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The function-call arguments whitespace guard (ghc-proxy `function-call-stream-guard.ts`): a
/// structural run longer than 20 or an in-string run longer than 256 is a broken-model signal, not
/// content. The state is per tool-call lane, because a run carries across deltas.
/// </summary>
public static class ResponsesFunctionCallGuard
{
    public const int MaxStructuralWhitespace = 20;

    public const int MaxStringWhitespace = 256;

    public const string TripMessage =
        "Received function call arguments delta containing more than 20 consecutive whitespace characters "
        + "outside a JSON string, or more than 256 inside one.";

    /// <summary>
    /// Advance the JSON string-escape state over one delta. True once the run exceeds the limit that
    /// applies to the context it is in; like the reference, the state is updated before returning.
    /// </summary>
    public static bool UpdateWhitespaceRunState(ref RunState state, ReadOnlySpan<char> chunk)
    {
        int count = state.ConsecutiveWhitespaceCount;
        bool inString = state.InString;
        bool escaped = state.Escaped;
        foreach (char value in chunk)
        {
            if (!inString)
            {
                if (value == '"')
                {
                    inString = true;
                    count = 0;
                    continue;
                }

                if (IsWhitespace(value))
                {
                    count++;
                    if (count > MaxStructuralWhitespace)
                    {
                        state = new RunState(count, inString, escaped);
                        return true;
                    }

                    continue;
                }

                count = 0;
                continue;
            }

            if (escaped)
            {
                escaped = false;
                count = 0;
                continue;
            }

            if (value == '\\')
            {
                escaped = true;
                count = 0;
                continue;
            }

            if (value == '"')
            {
                inString = false;
                count = 0;
                continue;
            }

            if (IsWhitespace(value))
            {
                count++;
                if (count > MaxStringWhitespace)
                {
                    state = new RunState(count, inString, escaped);
                    return true;
                }

                continue;
            }

            count = 0;
        }

        state = new RunState(count, inString, escaped);
        return false;
    }

    /// <summary>Space, CR, LF and TAB only; every other whitespace character is ordinary content.</summary>
    private static bool IsWhitespace(char value) => value is ' ' or '\r' or '\n' or '\t';
}
