namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>
/// `anthropic-beta` header check for extended context (`^context-\d+[km]-`, ghc-proxy
/// `transform/constants.ts` `CONTEXT_BETA_RE`). ASCII parser: no regex and no allocation.
/// </summary>
public static class ContextBetaParser
{
    private const string ContextPrefix = "context-";

    public static bool ExtendsContext(string? anthropicBetaHeader)
    {
        if (string.IsNullOrEmpty(anthropicBetaHeader))
        {
            return false;
        }

        ReadOnlySpan<char> header = anthropicBetaHeader.AsSpan();
        int start = 0;
        while (start <= header.Length)
        {
            int comma = header[start..].IndexOf(',');
            ReadOnlySpan<char> token = comma < 0 ? header[start..] : header[start..(start + comma)];
            if (IsContextToken(token.Trim()))
            {
                return true;
            }

            if (comma < 0)
            {
                break;
            }

            start += comma + 1;
        }

        return false;
    }

    private static bool IsContextToken(ReadOnlySpan<char> token)
    {
        if (!token.StartsWith(ContextPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        int index = ContextPrefix.Length;
        int digits = 0;
        while (index < token.Length && char.IsAsciiDigit(token[index]))
        {
            index++;
            digits++;
        }

        if (digits == 0 || index + 1 >= token.Length)
        {
            return false;
        }

        char unit = token[index];
        if (unit is not ('k' or 'm'))
        {
            return false;
        }

        index++;
        if (token[index] != '-')
        {
            return false;
        }

        return true;
    }
}
