namespace Ghcp.Kernel.JsonProbe;

/// <summary>An allocation-free walk over an object's properties.</summary>
internal struct JsonProbeProperties
{
    private readonly JsonProbeDocument? _document;
    private int _next;
    private int _remaining;
    private JsonProbeProperty _current;

    internal JsonProbeProperties(JsonProbeDocument document, int first, int count)
    {
        _document = document;
        _next = first;
        _remaining = count;
    }

    public readonly JsonProbeProperty Current => _current;

    public readonly JsonProbeProperties GetEnumerator() => this;

    public bool MoveNext()
    {
        if (_remaining == 0)
        {
            return false;
        }

        _remaining--;
        _current = new JsonProbeProperty(_document!, _next);
        _next = _document!.Token(_next + 1).Next;
        return true;
    }
}
