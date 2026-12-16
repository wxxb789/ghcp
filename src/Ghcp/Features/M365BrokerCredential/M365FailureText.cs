using System.Globalization;
using System.Text;
using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal static class M365FailureText
{
    private const int Limit = 600;

    internal static string Bound(string cause)
    {
        const string redacted = "[redacted]";
        var masked = new StringBuilder(Math.Min(cause.Length, Limit));
        ReadOnlySpan<char> remaining = cause;
        while (!remaining.IsEmpty && masked.Length < Limit)
        {
            if (char.IsWhiteSpace(remaining[0]))
            {
                masked.Append(remaining[0] == ' ' ? ' ' : '?');
                remaining = remaining[1..];
                continue;
            }

            int end = WordLength(remaining);
            ReadOnlySpan<char> word = remaining[..end];
            remaining = remaining[end..];
            if (word.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("Bearer:", StringComparison.OrdinalIgnoreCase))
            {
                remaining = remaining.TrimStart();
                remaining = remaining[WordLength(remaining)..];
                masked.Append(redacted);
            }
            else if (word.Contains("eyJ", StringComparison.OrdinalIgnoreCase) && word.Contains('.'))
            {
                masked.Append(redacted);
            }
            else
            {
                foreach (char character in word[..Math.Min(word.Length, Limit - masked.Length)])
                {
                    masked.Append(char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format
                        ? '?' : character);
                }
            }
        }

        return masked.Length > Limit ? masked.ToString(0, Limit) : masked.ToString();
    }

    private static int WordLength(ReadOnlySpan<char> text)
    {
        int end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return end;
    }

    internal static M365BrokerFailure Aggregate(M365FailureClass kind, List<M365BackendFailure> entries)
    {
        string hint = kind is M365FailureClass.InteractionRequired or M365FailureClass.NoUniqueAccount or M365FailureClass.Cancelled
            ? "no broker account matched; run ghcp m365 accounts or ghcp m365 login once"
            : "the selected account could not obtain a gateway token; pick another account";
        string detail = string.Join("; ", entries.Select(entry => $"{entry.Backend}: {entry.Class}: {entry.Cause}"));
        return new(kind, entries.LastOrDefault()?.Code,
            detail.Length == 0 ? hint : Bound(hint + "; " + detail), entries.AsReadOnly());
    }
}
