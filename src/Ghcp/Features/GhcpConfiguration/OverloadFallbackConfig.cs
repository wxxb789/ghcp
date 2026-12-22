using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

internal static class OverloadFallbackConfig
{
    // ECMAScript WhiteSpace and LineTerminator, the set String.prototype.trim removes. .NET's Trim()
    // does not match it: a copied config entry can keep a byte order mark the reference trims away.
    private static readonly char[] TrimCharacters =
        [.. "\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF"];

    public static OverloadFallbackMap Sanitize(IReadOnlyDictionary<string, string> entries, ILogger? logger)
    {
        var normalized = new Dictionary<string, (string Target, string OriginalSource)>(StringComparer.Ordinal);
        List<string>? invalid = null;

        foreach ((string source, string target) in entries)
        {
            string trimmedSource = source.Trim(TrimCharacters);
            string trimmedTarget = target.Trim(TrimCharacters);
            if (trimmedSource.Length == 0 || trimmedTarget.Length == 0 || trimmedSource == trimmedTarget)
            {
                (invalid ??= []).Add(source.Length == 0 ? "<blank>" : source);
            }
            else
            {
                normalized[trimmedSource] = (trimmedTarget, source);
            }
        }

        // Check both directions against the complete normalized map. Removing while scanning would keep
        // the second half of a reciprocal pair; longer cycles are allowed.
        var accepted = new List<KeyValuePair<string, string>>(normalized.Count);
        foreach ((string source, var pair) in normalized)
        {
            if (normalized.TryGetValue(pair.Target, out var reverse) && reverse.Target == source)
            {
                (invalid ??= []).Add(pair.OriginalSource);
            }
            else
            {
                accepted.Add(new(source, pair.Target));
            }
        }

        if (invalid is not null && logger is not null)
        {
            ConfigurationWarningLogger.InvalidOverloadFallbackEntries(logger, string.Join(", ", invalid));
        }

        return accepted.Count == 0 ? OverloadFallbackMap.Empty : new OverloadFallbackMap(accepted);
    }
}
