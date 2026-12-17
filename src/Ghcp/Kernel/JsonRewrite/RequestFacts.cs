namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Values and per-index marks the scan recorded for the op list. Concrete paths use the document's
/// original array indices (for example `messages[1]` or `messages[1].content[0]`).
/// </summary>
public sealed class RequestFacts
{
    private readonly Dictionary<string, Dictionary<JsonPatchPredicate, HashSet<int>>> _arrayRemovals =
        new(StringComparer.Ordinal);

    private readonly HashSet<(string Path, JsonPatchPredicate Predicate)> _pathMarks = [];

    private readonly Dictionary<(string Path, string Name), string> _values = [];

    public void MarkArrayElementRemoved(string arrayPath, JsonPatchPredicate predicate, int index)
    {
        if (!_arrayRemovals.TryGetValue(arrayPath, out Dictionary<JsonPatchPredicate, HashSet<int>>? predicates))
        {
            predicates = [];
            _arrayRemovals[arrayPath] = predicates;
        }

        if (!predicates.TryGetValue(predicate, out HashSet<int>? indices))
        {
            indices = [];
            predicates[predicate] = indices;
        }

        indices.Add(index);
    }

    public bool HasArrayRemovalMarks(string arrayPath, JsonPatchPredicate predicate) =>
        _arrayRemovals.TryGetValue(arrayPath, out Dictionary<JsonPatchPredicate, HashSet<int>>? predicates)
        && predicates.ContainsKey(predicate);

    public bool IsArrayElementRemoved(string arrayPath, JsonPatchPredicate predicate, int index) =>
        _arrayRemovals.TryGetValue(arrayPath, out Dictionary<JsonPatchPredicate, HashSet<int>>? predicates)
        && predicates.TryGetValue(predicate, out HashSet<int>? indices)
        && indices.Contains(index);

    public void MarkPath(string path, JsonPatchPredicate predicate) => _pathMarks.Add((path, predicate));

    public bool IsPathMarked(string path, JsonPatchPredicate predicate) => _pathMarks.Contains((path, predicate));

    public void SetValue(string path, string name, string value) => _values[(path, name)] = value;

    public string? GetValue(string path, string name) =>
        _values.TryGetValue((path, name), out string? value) ? value : null;
}
