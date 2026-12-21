namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// In-place edits computed for one Responses SSE data frame: JSON-string replacements at drifting
/// ID spans plus deletion spans that fold superseded duplicate keys. Kept ordered and
/// non-overlapping by <see cref="Normalize"/>; a replacement carries a value, a deletion does not.
/// </summary>
internal struct ResponsesFrameEdits
{
    private List<Edit>? _edits;

    public readonly int Count => _edits?.Count ?? 0;

    public readonly Edit this[int index] => _edits![index];

    public void Add(int start, int end, string? value)
    {
        (_edits ??= []).Add(new Edit(start, end, value));
    }

    public void Normalize()
    {
        if (_edits is null || _edits.Count <= 1)
        {
            return;
        }

        _edits.Sort(static (left, right) =>
            left.Start != right.Start ? left.Start.CompareTo(right.Start) : right.End.CompareTo(left.End));
        int write = 0;
        int end = -1;
        for (int read = 0; read < _edits.Count; read++)
        {
            Edit edit = _edits[read];
            if (edit.Start < end)
            {
                continue;
            }

            _edits[write++] = edit;
            end = edit.End;
        }

        if (write < _edits.Count)
        {
            _edits.RemoveRange(write, _edits.Count - write);
        }
    }

    internal readonly struct Edit
    {
        public Edit(int start, int end, string? value)
        {
            Start = start;
            End = end;
            Value = value;
        }

        public int Start { get; }

        public int End { get; }

        public string? Value { get; }
    }
}
