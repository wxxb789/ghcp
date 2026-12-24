using System.Buffers;
using System.Text.Json;

namespace Ghcp.MockUpstream;

/// <summary>
/// Counts the `GET /` reachability probes the capture mock answers and keeps `ignored.json` current.
/// The file is rewritten atomically (temp file + <see cref="File.Move(string, string, bool)"/>) on every
/// probe and never on shutdown, so its content does not depend on how the process ends.
/// </summary>
public sealed class MockIgnoredWriter
{
    private readonly object _gate = new();
    private readonly string? _path;
    private int _count;

    public MockIgnoredWriter(string? captureDirectory)
    {
        if (!string.IsNullOrEmpty(captureDirectory))
        {
            string directory = Path.GetFullPath(captureDirectory);
            Directory.CreateDirectory(directory);
            _path = Path.Combine(directory, "ignored.json");
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    /// <summary>Counts one served `GET /` and rewrites <c>ignored.json</c>.</summary>
    public void Record()
    {
        if (_path is null)
        {
            return;
        }

        lock (_gate)
        {
            _count++;
            string temporary = _path + ".tmp";
            File.WriteAllBytes(temporary, Encode(_count));
            File.Move(temporary, _path, overwrite: true);
        }
    }

    private static byte[] Encode(int count)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", 1);
            writer.WriteStartArray("ignored");
            writer.WriteStartObject();
            writer.WriteString("method", "GET");
            writer.WriteString("path", MockMessagesScript.RootPath);
            writer.WriteNumber("count", count);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
