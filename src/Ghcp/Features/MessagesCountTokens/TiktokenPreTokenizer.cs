using System.Buffers;
using System.Globalization;
using System.Text;
using Microsoft.ML.Tokenizers;

namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// tiktoken's pre-tokenization pattern as a scanner. The project bans constructed (and generated) Regex
/// instances, and the two tiktoken patterns are fixed, so each alternative is matched directly, in pattern
/// order, with the same greedy-then-backtrack order the reference regex uses. The oracle in
/// <c>Fixtures/MessagesCountTokens/tokenizer/</c> pins the resulting ids against `gpt-tokenizer@3.4.0`;
/// both reference patterns carry the `u` flag, so every category test and every run consumes whole code
/// points — a surrogate pair is the single letter or digit it encodes.
/// </summary>
public sealed class TiktokenPreTokenizer : PreTokenizer
{
    private readonly bool _caseAware;

    /// <param name="encoding">
    /// `o200k_base` uses the case-aware pair of word alternatives and `\s*[\r\n]+|\s+(?!\S)|\s+`;
    /// `cl100k_base` (and the p50k/r50k forms ghc-proxy bundles) uses `[^\r\n\p{L}\p{N}]?\p{L}+` and
    /// `\s+$|\s*[\r\n]|\s+(?!\S)|\s`.
    /// </param>
    public TiktokenPreTokenizer(TokenizerEncoding encoding) => _caseAware = encoding == TokenizerEncoding.O200kBase;

    public override IEnumerable<(int Offset, int Length)> PreTokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Split(text);
    }

    public override IEnumerable<(int Offset, int Length)> PreTokenize(ReadOnlySpan<char> text) =>
        Split(new string(text));

    private IEnumerable<(int Offset, int Length)> Split(string text)
    {
        int index = 0;
        while (index < text.Length)
        {
            int end = Match(text, index);
            if (end <= index)
            {
                // No alternative matched: emit one code point so the scan always advances.
                end = index + CategoryAt(text, index).Length;
            }

            yield return (index, end - index);
            index = end;
        }
    }

    private int Match(string text, int index)
    {
        int end;
        if (!_caseAware && (end = Contraction(text, index)) > index)
        {
            return end;
        }

        if (_caseAware)
        {
            if ((end = Word(text, index, upperFirst: true)) > index || (end = Word(text, index, upperFirst: false)) > index)
            {
                return end;
            }
        }
        else if ((end = PlainWord(text, index)) > index)
        {
            return end;
        }

        if ((end = Digits(text, index)) > index)
        {
            return end;
        }

        if ((end = Punctuation(text, index)) > index)
        {
            return end;
        }

        if (_caseAware)
        {
            if ((end = WhitespaceThenNewlineRun(text, index)) > index)
            {
                return end;
            }
        }
        else
        {
            if ((end = WhitespaceToEnd(text, index)) > index || (end = WhitespaceThenNewlineOnce(text, index)) > index)
            {
                return end;
            }
        }

        if ((end = TrailingWhitespace(text, index)) > index)
        {
            return end;
        }

        return Whitespace(text, index);
    }

    /// <summary>`(?i:'s|'t|'re|'ve|'m|'ll|'d)`, in pattern order (cl100k_base only; o200k_base embeds it as a suffix).</summary>
    private static int Contraction(string text, int index)
    {
        if (index + 1 >= text.Length || text[index] != '\'')
        {
            return -1;
        }

        char first = char.ToLowerInvariant(text[index + 1]);
        switch (first)
        {
            case 's' or 't' or 'm' or 'd':
                return index + 2;
            case 'r' or 'v':
                return index + 2 < text.Length && char.ToLowerInvariant(text[index + 2]) == 'e' ? index + 3 : -1;
            case 'l':
                return index + 2 < text.Length && char.ToLowerInvariant(text[index + 2]) == 'l' ? index + 3 : -1;
            default:
                return -1;
        }
    }

    /// <summary>`[^\r\n\p{L}\p{N}]?\p{L}+` (cl100k_base, p50k_base, p50k_edit, r50k_base).</summary>
    private static int PlainWord(string text, int index)
    {
        (UnicodeCategory category, int length) = CategoryAt(text, index);
        int next = index + length;
        if (next < text.Length && IsOptionalPrefix(text, index) && IsLetter(CategoryAt(text, next).Category))
        {
            return Letters(text, next);
        }

        return IsLetter(category) ? Letters(text, index) : -1;
    }

    /// <summary>
    /// `[^\r\n\p{L}\p{N}]?[\p{Lu}\p{Lt}\p{Lm}\p{Lo}\p{M}]*[\p{Ll}\p{Lm}\p{Lo}\p{M}]+(contraction)?`
    /// (<paramref name="upperFirst"/>) and
    /// `[^\r\n\p{L}\p{N}]?[\p{Lu}\p{Lt}\p{Lm}\p{Lo}\p{M}]+[\p{Ll}\p{Lm}\p{Lo}\p{M}]*(contraction)?`
    /// (otherwise) for o200k_base.
    /// </summary>
    private static int Word(string text, int index, bool upperFirst)
    {
        (UnicodeCategory category, int length) = CategoryAt(text, index);
        int next = index + length;
        if (next < text.Length && IsOptionalPrefix(text, index))
        {
            // The optional prefix is greedy: the engine only gives it back when the rest of the alternative
            // cannot match from the next character.
            int withPrefix = WordBody(text, next, upperFirst);
            if (withPrefix > 0)
            {
                return withPrefix;
            }
        }

        return WordBody(text, index, upperFirst);
    }

    private static int WordBody(string text, int start, bool upperFirst)
    {
        int end;
        if (upperFirst)
        {
            // U* L+ : the longest upper run that still leaves at least one lower-class character.
            int upperEnd = UpperRun(text, start);
            for (int candidate = upperEnd; candidate >= start; candidate = PreviousBoundary(text, candidate, start))
            {
                if (candidate < text.Length && IsLowerClass(CategoryAt(text, candidate).Category))
                {
                    end = LowerRun(text, candidate);
                    return WithContraction(text, end);
                }
            }

            return -1;
        }

        // U+ L* : at least one upper-class character, then the longest lower run.
        if (start >= text.Length || !IsUpperClass(CategoryAt(text, start).Category))
        {
            return -1;
        }

        end = LowerRun(text, UpperRun(text, start));
        return WithContraction(text, end);
    }

    private static int WithContraction(string text, int end)
    {
        int contraction = Contraction(text, end);
        return contraction > end ? contraction : end;
    }

    /// <summary>The largest code-point boundary strictly before <paramref name="boundary"/>, not below <paramref name="floor"/>.</summary>
    private static int PreviousBoundary(string text, int boundary, int floor)
    {
        int candidate = boundary - 1;
        if (candidate > floor && char.IsLowSurrogate(text[candidate]) && char.IsHighSurrogate(text[candidate - 1]))
        {
            candidate--;
        }

        return candidate;
    }

    /// <summary>`\p{N}{1,3}`.</summary>
    private static int Digits(string text, int index)
    {
        if (!IsNumber(CategoryAt(text, index).Category))
        {
            return -1;
        }

        int end = index;
        int count = 0;
        while (end < text.Length && count < 3)
        {
            (UnicodeCategory category, int length) = CategoryAt(text, end);
            if (!IsNumber(category))
            {
                break;
            }

            end += length;
            count++;
        }

        return end;
    }

    /// <summary>` ?[^\s\p{L}\p{N}]+[\r\n]*`, with o200k_base's `[\r\n/]*` tail.</summary>
    private int Punctuation(string text, int index)
    {
        (UnicodeCategory category, int length) = CategoryAt(text, index);
        int next = index + length;
        if (text[index] == ' ' && next < text.Length && IsPunctuationText(text, next))
        {
            return Tail(text, PunctuationRun(text, next));
        }

        return IsPunctuationText(text, index) ? Tail(text, PunctuationRun(text, index)) : -1;
    }

    private int Tail(string text, int end)
    {
        while (end < text.Length && (_caseAware ? text[end] is '\r' or '\n' or '/' : text[end] is '\r' or '\n'))
        {
            end++;
        }

        return end;
    }

    private static int PunctuationRun(string text, int index)
    {
        int end = index;
        while (end < text.Length && IsPunctuationText(text, end))
        {
            end += CategoryAt(text, end).Length;
        }

        return end;
    }

    /// <summary>`\s*[\r\n]+` (o200k_base): the longest whitespace run that leaves a newline run to consume.</summary>
    private static int WhitespaceThenNewlineRun(string text, int index)
    {
        int end = WhitespaceRun(text, index);
        for (int candidate = end; candidate >= index; candidate--)
        {
            if (candidate < text.Length && text[candidate] is '\r' or '\n')
            {
                int newlineEnd = candidate;
                while (newlineEnd < text.Length && text[newlineEnd] is '\r' or '\n')
                {
                    newlineEnd++;
                }

                return newlineEnd;
            }
        }

        return -1;
    }

    /// <summary>`\s+$` (cl100k_base): a whitespace run that reaches the end of the text.</summary>
    private static int WhitespaceToEnd(string text, int index)
    {
        if (!IsSpace(text[index]))
        {
            return -1;
        }

        int end = WhitespaceRun(text, index);
        return end == text.Length ? end : -1;
    }

    /// <summary>`\s*[\r\n]` (cl100k_base): the last newline of the whitespace run, alone.</summary>
    private static int WhitespaceThenNewlineOnce(string text, int index)
    {
        int end = WhitespaceRun(text, index);
        for (int candidate = end - 1; candidate >= index; candidate--)
        {
            if (text[candidate] is '\r' or '\n')
            {
                return candidate + 1;
            }
        }

        return -1;
    }

    /// <summary>`\s+(?!\S)`: a whitespace run that ends the text, trimmed to the longest run the lookahead allows.</summary>
    private static int TrailingWhitespace(string text, int index)
    {
        if (!IsSpace(text[index]))
        {
            return -1;
        }

        int end = WhitespaceRun(text, index);
        for (int candidate = end; candidate > index; candidate--)
        {
            if (candidate >= text.Length || !IsNonSpace(text[candidate]))
            {
                return candidate;
            }
        }

        return -1;
    }

    /// <summary>`\s+` for o200k_base, `\s` for cl100k_base.</summary>
    private int Whitespace(string text, int index)
    {
        if (!IsSpace(text[index]))
        {
            return -1;
        }

        return _caseAware ? WhitespaceRun(text, index) : index + 1;
    }

    private static int WhitespaceRun(string text, int index)
    {
        int end = index;
        while (end < text.Length && IsSpace(text[end]))
        {
            end++;
        }

        return end;
    }

    private static int Letters(string text, int index)
    {
        int end = index;
        while (end < text.Length && IsLetter(CategoryAt(text, end).Category))
        {
            end += CategoryAt(text, end).Length;
        }

        return end;
    }

    private static int UpperRun(string text, int index)
    {
        int end = index;
        while (end < text.Length && IsUpperClass(CategoryAt(text, end).Category))
        {
            end += CategoryAt(text, end).Length;
        }

        return end;
    }

    private static int LowerRun(string text, int index)
    {
        int end = index;
        while (end < text.Length && IsLowerClass(CategoryAt(text, end).Category))
        {
            end += CategoryAt(text, end).Length;
        }

        return end;
    }

    /// <summary>
    /// The code point at <paramref name="index"/> and its UTF-16 length. A lone surrogate decodes to U+FFFD,
    /// which no pattern class accepts as a letter, a number or whitespace — the same answer a `u`-flag regex
    /// gives a surrogate code point.
    /// </summary>
    private static (UnicodeCategory Category, int Length) CategoryAt(string text, int index)
    {
        if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) == OperationStatus.Done)
        {
            return (Rune.GetUnicodeCategory(rune), consumed);
        }

        return (Rune.GetUnicodeCategory(Rune.ReplacementChar), 1);
    }

    private static bool IsLetter(UnicodeCategory category) => category is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter;

    private static bool IsNumber(UnicodeCategory category) => category is
        UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    /// <summary>`[\p{Lu}\p{Lt}\p{Lm}\p{Lo}\p{M}]`.</summary>
    private static bool IsUpperClass(UnicodeCategory category) => category is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
        or UnicodeCategory.EnclosingMark;

    /// <summary>`[\p{Ll}\p{Lm}\p{Lo}\p{M}]`.</summary>
    private static bool IsLowerClass(UnicodeCategory category) => category is
        UnicodeCategory.LowercaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>`[^\r\n\p{L}\p{N}]`.</summary>
    private static bool IsOptionalPrefix(string text, int index) =>
        text[index] is not ('\r' or '\n')
        && CategoryAt(text, index).Category is var prefix && !IsLetter(prefix) && !IsNumber(prefix);

    /// <summary>`[^\s\p{L}\p{N}]`.</summary>
    private static bool IsPunctuationText(string text, int index)
    {
        if (IsSpace(text[index]))
        {
            return false;
        }

        UnicodeCategory category = CategoryAt(text, index).Category;
        return !IsLetter(category) && !IsNumber(category);
    }

    private static bool IsNonSpace(char value) => !IsSpace(value);

    /// <summary>JavaScript `\s`: ES2015+ WhiteSpace and LineTerminator, without U+0085 and with U+FEFF.</summary>
    private static bool IsSpace(char value) => value switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' => true,
        '\u00A0' or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF' => true,
        >= '\u2000' and <= '\u200A' => true,
        _ => false,
    };
}
