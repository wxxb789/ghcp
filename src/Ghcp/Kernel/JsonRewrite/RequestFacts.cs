using System.Collections;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Values and per-index marks the scan recorded for the op list. Concrete paths use the document's
/// original array indices (for example `messages[1]` or `messages[1].content[0]`).
/// </summary>
public sealed class RequestFacts
{
    private Dictionary<string, Dictionary<JsonPatchPredicate, HashSet<int>>>? _arrayRemovals;

    private HashSet<(string Path, JsonPatchPredicate Predicate)>? _pathMarks;

    private Dictionary<(string Path, string Name), string>? _values;

    internal BitArray? ResponsesToolNormalization { get; set; }

    /// <summary>
    /// The Responses scan visited `input` and every content array below it, so its marker-emptied marks
    /// are complete for all of them, including the arrays with none.
    /// </summary>
    internal bool ResponsesInputScanned { get; set; }

    public OutputConfigFormatState OutputConfigFormat { get; set; }

    public bool OutputConfigFormatStrict { get; set; }

    public bool OutputConfigFormatDescription { get; set; }

    public void MarkArrayElementRemoved(string arrayPath, JsonPatchPredicate predicate, int index)
    {
        _arrayRemovals ??= new Dictionary<string, Dictionary<JsonPatchPredicate, HashSet<int>>>(StringComparer.Ordinal);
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
        (ResponsesInputScanned
            && predicate == JsonPatchPredicate.SubagentMarkerEmptied
            && arrayPath.StartsWith("input", StringComparison.Ordinal))
        || (_arrayRemovals is not null
            && _arrayRemovals.TryGetValue(arrayPath, out Dictionary<JsonPatchPredicate, HashSet<int>>? predicates)
            && predicates.ContainsKey(predicate));

    public bool HasAnyArrayRemovalMarks => ResponsesInputScanned || (_arrayRemovals is not null && _arrayRemovals.Count > 0);

    /// <summary>True when the scan proved that <paramref name="predicate"/> removes nothing anywhere.</summary>
    internal bool RemovesNothing(JsonPatchPredicate predicate) =>
        ResponsesInputScanned && predicate == JsonPatchPredicate.SubagentMarkerEmptied && _arrayRemovals is null;

    public bool IsArrayElementRemoved(string arrayPath, JsonPatchPredicate predicate, int index) =>
        _arrayRemovals is not null
        && _arrayRemovals.TryGetValue(arrayPath, out Dictionary<JsonPatchPredicate, HashSet<int>>? predicates)
        && predicates.TryGetValue(predicate, out HashSet<int>? indices)
        && indices.Contains(index);

    public void MarkPath(string path, JsonPatchPredicate predicate)
    {
        _pathMarks ??= [];
        _pathMarks.Add((path, predicate));
    }

    public bool IsPathMarked(string path, JsonPatchPredicate predicate) =>
        _pathMarks is not null && _pathMarks.Contains((path, predicate));

    public void SetValue(string path, string name, string value)
    {
        _values ??= [];
        _values[(path, name)] = value;
    }

    public string? GetValue(string path, string name) =>
        _values is not null && _values.TryGetValue((path, name), out string? value) ? value : null;
}
