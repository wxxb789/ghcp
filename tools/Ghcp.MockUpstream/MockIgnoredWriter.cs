using System.Buffers;
using System.Text.Json;

namespace Ghcp.MockUpstream;

/// <summary>
/// Counts the `GET /` and `HEAD /` reachability probes the capture mock answers and keeps `ignored.json`
/// current. Each listed root method has its own counter. The file is rewritten atomically (temp file +
/// <see cref="File.Move(string, string, bool)"/>) on every probe and never on shutdown, so its content does
/// not depend on how the process ends.
/// </summary>
public sealed class MockIgnoredWriter
{
    private static readonly string[] RootMethods = ["GET", "HEAD"];

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    public MockIgnoredWriter(string? captureDirectory)
    {
        if (!string.IsNullOrEmpty(captureDirectory))
        {
            string directory = Path.GetFullPath(captureDirectory);
            Directory.CreateDirectory(directory);
            _path = Path.Combine(directory, "ignored.json");
        }
    }

    public int Count(string method)
    {
        lock (_gate)
        {
            return _counts.TryGetValue(method, out int count) ? count : 0;
        }
    }

    /// <summary>Counts one served root probe for the method and rewrites <c>ignored.json</c>.</summary>
    public void Record(string method)
    {
        if (!RootMethods.Contains(method, StringComparer.Ordinal))
        {
            // A served request outside the listed root methods would otherwise vanish from every artifact.
            throw new InvalidOperationException($"the capture mock counts only {string.Join(" and ", RootMethods)} root probes; got {method}");
        }

        if (_path is null)
        {
            return;
        }

        lock (_gate)
        {
            _counts[method] = (_counts.TryGetValue(method, out int current) ? current : 0) + 1;
            string temporary = _path + ".tmp";
            File.WriteAllBytes(temporary, Encode());
            File.Move(temporary, _path, overwrite: true);
        }
    }

    private byte[] Encode()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", 1);
            writer.WriteStartArray("ignored");

            foreach (string method in RootMethods)
            {
                if (!_counts.TryGetValue(method, out int count))
                {
                    continue;
                }

                writer.WriteStartObject();
                writer.WriteString("method", method);
                writer.WriteString("path", MockMessagesScript.RootPath);
                writer.WriteNumber("count", count);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
