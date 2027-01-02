using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    // One buffer and writer serve every tool of the pass.
    private JsonRewriteBuffer? _toolBuffer;
    private Utf8JsonWriter? _toolWriter;
    private HashSet<int>? _toolChanges;

    private bool NormalizeResponsesTool(ref ReadOnlyMemory<byte> current)
    {
        if (_toolBuffer is null)
        {
            _toolBuffer = new JsonRewriteBuffer(Math.Max(1024, current.Length));
            _toolWriter = new Utf8JsonWriter(_toolBuffer);
        }
        else
        {
            _toolBuffer.Clear();
            _toolWriter!.Reset(_toolBuffer);
        }

        if (!ResponsesToolNormalizer.TryNormalize(current.Span, _facts, _toolWriter!, _toolChanges ??= [], out ReadOnlyMemory<byte> shim))
        {
            return false;
        }

        if (shim.IsEmpty)
        {
            _toolWriter!.Flush();
            shim = _toolBuffer.WrittenMemory.ToArray();
        }

        current = shim;
        return true;
    }
}
