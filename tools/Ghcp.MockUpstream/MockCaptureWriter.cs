using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public sealed class MockCaptureWriter
{
    public const string PathKey = "path";

    public const string BodyKey = "body";

    public const string BodySha256Key = "bodySha256";

    public const string RequestIdKey = "requestId";

    public const string HeadersKey = "headers";

    public const string HeaderValuesKey = "headerValues";

    public const string CredentialsValidKey = "credentialsValid";

    public const string EditorVersionKey = "editorVersion";

    public const string ServedKey = "served";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string[] _paths;
    private readonly object _gate = new();

    public MockCaptureWriter(string? directory, string? mirrorDirectory = null)
    {
        if (string.IsNullOrEmpty(directory))
        {
            directory = mirrorDirectory;
            mirrorDirectory = null;
        }

        if (string.IsNullOrEmpty(directory))
        {
            _paths = [];
            return;
        }

        string fullDirectory = Path.GetFullPath(directory);
        string fileName = $"requests-{Environment.ProcessId}-{Guid.NewGuid():N}.jsonl";
        Directory.CreateDirectory(fullDirectory);
        string capturePath = Path.Combine(fullDirectory, fileName);

        if (!string.IsNullOrEmpty(mirrorDirectory))
        {
            string fullMirrorDirectory = Path.GetFullPath(mirrorDirectory);
            if (Path.GetRelativePath(fullDirectory, fullMirrorDirectory) != ".")
            {
                Directory.CreateDirectory(fullMirrorDirectory);
                _paths = [capturePath, Path.Combine(fullMirrorDirectory, fileName)];
                return;
            }
        }

        _paths = [capturePath];
    }

    public void Append(string path, byte[] body, HttpRequest request, bool credentialsValid, string? account = null)
    {
        if (_paths.Length == 0)
        {
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(body.Length + 256);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(PathKey, path);
            writer.WriteString("method", request.Method);
            writer.WriteString(BodyKey, Encoding.UTF8.GetString(body));
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(body, hash);
            writer.WriteString(BodySha256Key, Convert.ToHexStringLower(hash));
            writer.WriteString(RequestIdKey, request.Headers["x-request-id"].FirstOrDefault());
            writer.WriteStartArray(HeadersKey);

            foreach (string name in request.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase))
            {
                writer.WriteStringValue(name.ToLowerInvariant());
            }

            writer.WriteEndArray();
            writer.WriteStartObject(HeaderValuesKey);
            foreach (string name in new[]
            {
                "x-initiator",
                "x-interaction-type",
                "x-interaction-id",
                "x-agent-task-id",
                "x-parent-agent-id",
                "x-client-machine-id",
                "anthropic-beta",
                "x-github-api-version",
                "copilot-vision-request",
                "x-session-id",
                "x-client-session-id",
                "x-client-request-id",
                "x-client-agent-id",
                "x-client-agent-task-id",
                "x-client-agent-session-id",
                "x-client-agent-subagent-id",
            })
            {
                if (request.Headers.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values) && values.Count > 0)
                {
                    writer.WriteString(name, values.ToString());
                }
            }

            writer.WriteEndObject();
            writer.WriteBoolean(CredentialsValidKey, credentialsValid);
            if (!string.IsNullOrEmpty(account))
            {
                writer.WriteString("account", account);
            }

            string editorVersion = request.Headers["editor-version"].ToString();
            writer.WriteString(EditorVersionKey, string.IsNullOrEmpty(editorVersion) ? null : editorVersion);
            writer.WriteEndObject();
        }

        string line = Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";

        lock (_gate)
        {
            foreach (string capturePath in _paths)
            {
                File.AppendAllText(capturePath, line, Utf8);
            }
        }
    }

    /// <summary>Records one request the `--messages-script` mode served, body included.</summary>
    public void AppendServed(string method, string path, byte[] body)
    {
        if (_paths.Length == 0)
        {
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(body.Length + 128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("method", method);
            writer.WriteString(PathKey, path);
            writer.WriteBoolean(ServedKey, true);
            writer.WriteString(BodyKey, Encoding.UTF8.GetString(body));
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(body, hash);
            writer.WriteString(BodySha256Key, Convert.ToHexStringLower(hash));
            writer.WriteEndObject();
        }

        AppendLine(buffer.WrittenSpan);
    }

    /// <summary>Records one unlisted request; its body is never written.</summary>
    public void AppendUnlisted(string method, string path)
    {
        if (_paths.Length == 0)
        {
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("method", method);
            writer.WriteString(PathKey, path);
            writer.WriteBoolean(ServedKey, false);
            writer.WriteEndObject();
        }

        AppendLine(buffer.WrittenSpan);
    }

    private void AppendLine(ReadOnlySpan<byte> json)
    {
        string line = Encoding.UTF8.GetString(json) + "\n";

        lock (_gate)
        {
            foreach (string capturePath in _paths)
            {
                File.AppendAllText(capturePath, line, Utf8);
            }
        }
    }
}
