using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.FailedPayloadDump;

/// <summary>
/// Pure payload/filename/prune rules for <c>dumps/400-&lt;timestamp&gt;.json</c>: the reference's
/// <c>{timestamp, error:{status,message}, payload}</c> shape where <c>payload</c> is the shaped upstream
/// request body, newest 20 files retained. No IO happens here.
/// </summary>
public static class FailedPayloadDumpWriter
{
    public const string DirectoryName = "dumps";

    public const int RetainedFiles = 20;

    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The raw UTC timestamp written into the file (colons and dots intact).</summary>
    public static string Timestamp(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    /// <summary>The filename timestamp with every <c>:</c> and <c>.</c> replaced by <c>-</c>.</summary>
    public static string FileName(DateTimeOffset timestamp) =>
        "400-" + Timestamp(timestamp).Replace(':', '-').Replace('.', '-') + ".json";

    /// <summary>
    /// The exact dump bytes, or <c>null</c> when this failure must not dump: only an upstream 400 with a
    /// JSON request body qualifies. Headers are never part of the document.
    /// </summary>
    public static byte[]? Build(UpstreamFailedPayload failure, DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (failure.Status != 400)
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(failure.UpstreamBody, new JsonDocumentOptions { MaxDepth = 1024 });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var buffer = new ArrayBufferWriter<byte>(Math.Max(256, failure.UpstreamBody.Length + 128));
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("timestamp", Timestamp(timestamp));
                writer.WriteStartObject("error");
                writer.WriteNumber("status", failure.Status);
                writer.WriteString("message", failure.DefaultError);
                writer.WriteEndObject();
                writer.WritePropertyName("payload");
                document.RootElement.WriteTo(writer);
                writer.WriteEndObject();
            }

            byte[] json = buffer.WrittenSpan.ToArray();
            var withNewline = new byte[json.Length + 1];
            json.CopyTo(withNewline, 0);
            withNewline[^1] = (byte)'\n';
            return withNewline;
        }
    }

    /// <summary>True for a file this writer owns: <c>^\d{3}-</c> and <c>.json</c>.</summary>
    public static bool IsDumpFile(string name)
    {
        if (name.Length < 6 || !name.EndsWith(".json", StringComparison.Ordinal))
        {
            return false;
        }

        return char.IsAsciiDigit(name[0]) && char.IsAsciiDigit(name[1]) && char.IsAsciiDigit(name[2]) && name[3] == '-';
    }

    /// <summary>
    /// The dump files to delete so the newest <see cref="RetainedFiles"/> remain. Ordering is ordinal by
    /// filename, so the escaped timestamps sort chronologically. Non-matching names are never returned.
    /// </summary>
    public static IReadOnlyList<string> Expired(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var dumpFiles = names
            .Select(Path.GetFileName)
            .Where(static name => name is not null && IsDumpFile(name))
            .Select(static name => name!)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToList();
        int excess = dumpFiles.Count - RetainedFiles;
        return excess <= 0 ? [] : dumpFiles.Take(excess).ToList();
    }
}
