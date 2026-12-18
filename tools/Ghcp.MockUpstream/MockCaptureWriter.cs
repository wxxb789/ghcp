using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public sealed class MockCaptureWriter
{
    public const string PathKey = "path";

    public const string BodyKey = "body";

    public const string HeadersKey = "headers";

    public const string HeaderValuesKey = "headerValues";

    public const string CredentialsValidKey = "credentialsValid";

    public const string EditorVersionKey = "editorVersion";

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

    public void Append(string path, byte[] body, HttpRequest request, bool credentialsValid)
    {
        if (_path is null)
        {
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(body.Length + 256);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(PathKey, path);
            writer.WriteString(BodyKey, Encoding.UTF8.GetString(body));
            writer.WriteStartArray(HeadersKey);

            foreach (string name in request.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase))
            {
                writer.WriteStringValue(name.ToLowerInvariant());
            }

            writer.WriteEndArray();
            writer.WriteStartObject(HeaderValuesKey);
            foreach (string name in new[] { "x-initiator", "x-interaction-type", "anthropic-beta" })
            {
                if (request.Headers.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values) && values.Count > 0)
                {
                    writer.WriteString(name, values.ToString());
                }
            }

            writer.WriteEndObject();
            writer.WriteBoolean(CredentialsValidKey, credentialsValid);

            string editorVersion = request.Headers["editor-version"].ToString();
            writer.WriteString(EditorVersionKey, string.IsNullOrEmpty(editorVersion) ? null : editorVersion);
            writer.WriteEndObject();
        }

        string line = Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";

        lock (_gate)
        {
            File.AppendAllText(_path, line, Utf8);
        }
    }
}
