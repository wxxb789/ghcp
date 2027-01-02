namespace Ghcp.Kernel.JsonProbe;

/// <summary>An allocation-free walk over an array's elements.</summary>
internal struct JsonProbeElements
{
    private readonly JsonProbeDocument? _document;
    private int _next;
    private int _remaining;
    private JsonProbeValue _current;

    internal JsonProbeElements(JsonProbeDocument document, int first, int count)
    {
        _document = document;
        _next = first;
        _remaining = count;
    }

    public readonly JsonProbeValue Current => _current;

    public readonly JsonProbeElements GetEnumerator() => this;

    public bool MoveNext()
    {
        if (_remaining == 0)
        {
            return false;
        }

        _remaining--;
        _current = new JsonProbeValue(_document!, _next);
        _next = _document!.Token(_next).Next;
        return true;
    }
}
