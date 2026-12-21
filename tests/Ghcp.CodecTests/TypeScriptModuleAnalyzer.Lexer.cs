using System.Globalization;
using System.Text;

namespace Ghcp.CodecTests;

internal static partial class TypeScriptModuleAnalyzer
{
    private sealed partial class Parser
    {
        private static List<Token> Tokenize(string source)
        {
            var tokens = new List<Token>();
            int index = 0;
            int line = 1;
            while (index < source.Length)
            {
                char current = source[index];
                if (char.IsWhiteSpace(current))
                {
                    if (current == '\n')
                    {
                        line++;
                    }

                    index++;
                    continue;
                }

                if (current == '/' && index + 1 < source.Length && source[index + 1] == '/')
                {
                    index += 2;
                    while (index < source.Length && source[index] is not ('\n' or '\r'))
                    {
                        index++;
                    }

                    continue;
                }

                if (current == '/' && index + 1 < source.Length && source[index + 1] == '*')
                {
                    index += 2;
                    while (index + 1 < source.Length && !(source[index] == '*' && source[index + 1] == '/'))
                    {
                        if (source[index] == '\n')
                        {
                            line++;
                        }

                        index++;
                    }

                    index = Math.Min(source.Length, index + 2);
                    continue;
                }

                if (current is '\'' or '"')
                {
                    int startLine = line;
                    int start = index++;
                    string decoded = ReadQuoted(source, ref index, current);
                    tokens.Add(new Token(TokenKind.String, source[start..index], decoded, null, startLine));
                    continue;
                }

                if (current == '`')
                {
                    int startLine = line;
                    int start = index++;
                    List<string> parts = ReadTemplate(source, ref index, ref line);
                    tokens.Add(new Token(TokenKind.Template, source[start..index], null, parts, startLine));
                    continue;
                }

                if (char.IsAsciiDigit(current) || (current == '.' && index + 1 < source.Length && char.IsAsciiDigit(source[index + 1])))
                {
                    int start = index++;
                    while (index < source.Length
                        && (char.IsAsciiLetterOrDigit(source[index]) || source[index] is '.' or '_'))
                    {
                        index++;
                    }

                    tokens.Add(new Token(TokenKind.Number, source[start..index], null, null, line));
                    continue;
                }

                if (char.IsLetter(current) || current is '_' or '$')
                {
                    int start = index++;
                    while (index < source.Length && IsIdentifierContinuation(source[index]))
                    {
                        index++;
                    }

                    tokens.Add(new Token(TokenKind.Identifier, source[start..index], null, null, line));
                    continue;
                }

                string? punctuation = null;
                foreach (string candidate in MultiPunctuation)
                {
                    if (source.AsSpan(index).StartsWith(candidate, StringComparison.Ordinal))
                    {
                        punctuation = candidate;
                        break;
                    }
                }

                if (punctuation is not null)
                {
                    tokens.Add(new Token(TokenKind.Punct, punctuation, null, null, line));
                    index += punctuation.Length;
                    continue;
                }

                tokens.Add(new Token(TokenKind.Punct, current.ToString(), null, null, line));
                index++;
            }

            tokens.Add(new Token(TokenKind.EndOfFile, string.Empty, null, null, line));
            return tokens;
        }

        private static bool IsIdentifierContinuation(char value) =>
            value is '_' or '$' || char.IsLetter(value)
            || char.GetUnicodeCategory(value) == UnicodeCategory.DecimalDigitNumber;

        private static string ReadQuoted(string source, ref int index, char quote)
        {
            var builder = new StringBuilder();
            while (index < source.Length)
            {
                char current = source[index++];
                if (current == quote)
                {
                    return builder.ToString();
                }

                if (current != '\\' || index >= source.Length)
                {
                    builder.Append(current);
                    continue;
                }

                char escaped = source[index++];
                switch (escaped)
                {
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'v':
                        builder.Append('\v');
                        break;
                    case '0':
                        builder.Append('\0');
                        break;
                    case 'x' when index + 2 <= source.Length:
                        builder.Append((char)int.Parse(source.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        index += 2;
                        break;
                    case 'u' when index + 4 <= source.Length && source[index] != '{':
                        builder.Append((char)int.Parse(source.AsSpan(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        index += 4;
                        break;
                    default:
                        builder.Append(escaped);
                        break;
                }
            }

            throw new InvalidOperationException("unterminated string literal");
        }

        private static List<string> ReadTemplate(string source, ref int index, ref int line)
        {
            var parts = new List<string>();
            while (index < source.Length)
            {
                char current = source[index];
                if (current == '\\')
                {
                    index += Math.Min(2, source.Length - index);
                    continue;
                }

                if (current == '`')
                {
                    index++;
                    return parts;
                }

                if (current == '\n')
                {
                    line++;
                    index++;
                    continue;
                }

                if (current == '$' && index + 1 < source.Length && source[index + 1] == '{')
                {
                    index += 2;
                    int start = index;
                    int depth = 1;
                    while (index < source.Length && depth > 0)
                    {
                        char inner = source[index];
                        if (inner == '\'' || inner == '"')
                        {
                            char quote = inner;
                            index++;
                            while (index < source.Length && source[index] != quote)
                            {
                                index += source[index] == '\\' ? Math.Min(2, source.Length - index) : 1;
                            }

                            if (index < source.Length)
                            {
                                index++;
                            }

                            continue;
                        }

                        if (inner == '`')
                        {
                            index++;
                            SkipNestedTemplate(source, ref index);
                            continue;
                        }

                        if (inner == '/' && index + 1 < source.Length && source[index + 1] == '/')
                        {
                            index += 2;
                            while (index < source.Length && source[index] is not ('\n' or '\r'))
                            {
                                index++;
                            }

                            continue;
                        }

                        if (inner == '/' && index + 1 < source.Length && source[index + 1] == '*')
                        {
                            index += 2;
                            while (index + 1 < source.Length && !(source[index] == '*' && source[index + 1] == '/'))
                            {
                                index++;
                            }

                            index = Math.Min(source.Length, index + 2);
                            continue;
                        }

                        if (inner == '{')
                        {
                            depth++;
                        }
                        else if (inner == '}')
                        {
                            depth--;
                            if (depth == 0)
                            {
                                break;
                            }
                        }
                        else if (inner == '\n')
                        {
                            line++;
                        }

                        index++;
                    }

                    parts.Add(source[start..index]);
                    if (index < source.Length && source[index] == '}')
                    {
                        index++;
                    }

                    continue;
                }

                index++;
            }

            throw new InvalidOperationException("unterminated template literal");
        }

        private static void SkipNestedTemplate(string source, ref int index)
        {
            while (index < source.Length)
            {
                char current = source[index++];
                if (current == '\\' && index < source.Length)
                {
                    index++;
                    continue;
                }

                if (current == '`')
                {
                    return;
                }

                if (current == '$' && index < source.Length && source[index] == '{')
                {
                    index++;
                    int depth = 1;
                    while (index < source.Length && depth > 0)
                    {
                        char inner = source[index++];
                        if (inner == '{')
                        {
                            depth++;
                        }
                        else if (inner == '}')
                        {
                            depth--;
                        }
                    }
                }
            }
        }
    }
}
