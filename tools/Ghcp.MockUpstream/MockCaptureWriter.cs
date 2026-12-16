using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public sealed class MockCaptureWriter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string? _path;
    private readonly object _gate = new();

    public MockCaptureWriter(string? directory)
    {
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            _path = Path.Combine(
                directory,
                $"requests-{Environment.ProcessId}-{Guid.NewGuid():N}.jsonl");
        }
    }

    public void Append(string path, byte[] body)
    {
        if (_path is null)
        {
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(body.Length + 64);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("path", path);
            writer.WriteString("body", Encoding.UTF8.GetString(body));
            writer.WriteEndObject();
        }

        string line = Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";

        lock (_gate)
        {
            File.AppendAllText(_path, line, Utf8);
        }
    }
}
