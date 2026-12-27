namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>
/// Anchored wildcard matching where only `*` is special and every other character is literal
/// (ghc-proxy `model-rewrite.ts` `matchesGlob`, ordinal semantics, no regex).
/// </summary>
public static class ModelGlob
{
    public static bool Matches(string pattern, string value)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(value);

        if (pattern.IndexOf('*') < 0)
        {
            return string.Equals(pattern, value, StringComparison.Ordinal);
        }

        int patternIndex = 0;
        int valueIndex = 0;
        int starIndex = -1;
        int starValue = 0;
        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex;
                starValue = valueIndex;
                patternIndex++;
            }
            else if (patternIndex < pattern.Length
                && pattern[patternIndex] == value[valueIndex])
            {
                patternIndex++;
                valueIndex++;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                starValue++;
                valueIndex = starValue;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }
}
