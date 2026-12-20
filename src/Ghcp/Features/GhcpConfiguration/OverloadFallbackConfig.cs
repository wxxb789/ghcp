using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

internal static class OverloadFallbackConfig
{
    public static OverloadFallbackMap Sanitize(IReadOnlyDictionary<string, string> entries, ILogger? logger)
    {
        var normalized = new Dictionary<string, (string Target, string OriginalSource)>(StringComparer.Ordinal);
        List<string>? invalid = null;

        foreach ((string source, string target) in entries)
        {
            string trimmedSource = source.Trim();
            string trimmedTarget = target.Trim();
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
