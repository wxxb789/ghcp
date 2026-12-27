using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Ghcp.Kernel.Wire;

/// <summary>Exact, already-sanitized source and target model IDs for one overload fallback hop.</summary>
public sealed class OverloadFallbackMap
{
    private readonly FrozenDictionary<string, string> _targets;

    internal OverloadFallbackMap(IEnumerable<KeyValuePair<string, string>> sanitizedEntries) =>
        _targets = sanitizedEntries.ToFrozenDictionary(StringComparer.Ordinal);

    public static OverloadFallbackMap Empty { get; } = new([]);

    public IReadOnlyDictionary<string, string> Entries => _targets;

    public bool TryGetTarget(string sourceModel, [NotNullWhen(true)] out string? targetModel) =>
        _targets.TryGetValue(sourceModel, out targetModel);
}
