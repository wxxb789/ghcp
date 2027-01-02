namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// An issue path held by value: a valid request walks every field, so a path allocates only when an
/// issue is recorded.
/// </summary>
internal readonly struct ResponsesPath
{
    private readonly ResponsesPathSegments _segments;
    private readonly int _count;

    private ResponsesPath(in ResponsesPath parent, string? name, int index)
    {
        _segments = parent._segments;
        _count = parent._count + 1;
        _segments[parent._count] = new ResponsesPathSegment(name, index);
    }

    public static implicit operator ResponsesPath(string name) => default(ResponsesPath).Then(name);

    public ResponsesPath Then(string name) => new(in this, name, 0);

    public ResponsesPath Then(int index) => new(in this, null, index);

    public object[] ToSegments()
    {
        var result = new object[_count];
        for (int position = 0; position < _count; position++)
        {
            ResponsesPathSegment segment = _segments[position];
            result[position] = segment.Name is { } name ? name : segment.Index;
        }

        return result;
    }
}
