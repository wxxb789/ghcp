using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// The `config.json` writer (ghc-proxy <c>src/lib/config.ts:241-310</c>): updates one top-level
/// field, preserves unknown key lexemes/order, and serializes the updated value with a 2-space
/// indent, LF newlines and no trailing newline.
/// </summary>
public sealed partial class ConfigFileStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathGates =
        new(StringComparer.Ordinal);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonWriterOptions ValueWriterOptions = new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _configPath;
    private readonly IOwnerOnlyFileStore _fileStore;
    private readonly Action<string> _warn;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate;
    private GhcpConfigFile _snapshot;

    public ConfigFileStore(
        string configPath,
        IOwnerOnlyFileStore fileStore,
        Action<string> warn,
        ILogger? logger = null,
        GhcpConfigFile? initialSnapshot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(warn);

        _configPath = configPath;
        _fileStore = fileStore;
        _warn = warn;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _gate = PathGates.GetOrAdd(Path.GetFullPath(configPath), static _ => new SemaphoreSlim(1, 1));
        _snapshot = initialSnapshot ?? GhcpConfigFile.Empty;
    }

    public string ConfigPath => _configPath;

    public GhcpConfigFile Current => Volatile.Read(ref _snapshot);

    public void RestoreSnapshot(GhcpConfigFile snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _snapshot, snapshot);
    }

    public Task WriteFieldAsync(
        string key,
        JsonNode? value,
        bool failOnReadError,
        CancellationToken cancellationToken) =>
        UpdateFieldAsync(key, _ => value, failOnReadError, cancellationToken);

    /// <summary>
    /// Reads the current config, computes the updated field value from the raw stored value and
    /// writes the merged document atomically. Concurrent in-process updates on the same resolved
    /// path are serialized.
    /// </summary>
    public async Task UpdateFieldAsync(
        string key,
        Func<JsonElement?, JsonNode?> update,
        bool failOnReadError,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(update);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            try
            {
                List<Member> members = await ReadMembersAsync(failOnReadError, cancellationToken);
                int existingIndex = FindMember(members, key);
                JsonElement? stored = existingIndex >= 0
                    ? ParseStoredValue(members[existingIndex].ValueText)
                    : null;
                JsonNode? updated = update(stored);
                string output = SerializeMerged(members, existingIndex, key, updated);
                byte[] bytes = Utf8NoBom.GetBytes(output);
                await _fileStore.WriteAtomicallyAsync(
                    _configPath,
                    async (stream, token) => await stream.WriteAsync(bytes, token),
                    cancellationToken);
                RefreshSnapshot(output, cancellationToken);
            }
            catch (Exception ex)
            {
                LogFailedWrite(_logger, ex.Message);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<Member>> ReadMembersAsync(bool failOnReadError, CancellationToken cancellationToken)
    {
        byte[]? bytes;
        try
        {
            bytes = await _fileStore.ReadAllBytesAsync(_configPath, _warn, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            bytes = null;
        }
        catch (DirectoryNotFoundException)
        {
            bytes = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return HandleReadError(ex.Message, failOnReadError);
        }

        if (bytes is null)
        {
            return [];
        }

        string text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                MaxDepth = ConfigFileReader.MaximumDepth,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return HandleReadError("config.json is not a JSON object", failOnReadError);
            }
        }
        catch (JsonException ex)
        {
            return HandleReadError(ex.Message, failOnReadError);
        }

        return ScanTopLevelMembers(text);
    }

    private List<Member> HandleReadError(string reason, bool failOnReadError)
    {
        if (failOnReadError)
        {
            throw new ConfigFileStoreException($"Could not read existing config.json: {reason}.");
        }

        _warn($"Could not read existing config.json: {reason}. Starting fresh.");
        return [];
    }

    private static JsonElement? ParseStoredValue(string rawValue)
    {
        using JsonDocument document = JsonDocument.Parse(rawValue);
        JsonElement root = document.RootElement;
        return root.ValueKind == JsonValueKind.Null ? null : root.Clone();
    }

    private void RefreshSnapshot(string output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GhcpConfigFile refreshed;
        try
        {
            refreshed = new ConfigFileReader(_fileStore).ReadDecodedText(output, _warn, _logger);
        }
        catch (GhcpConfigurationException)
        {
            refreshed = GhcpConfigFile.Empty;
        }

        Volatile.Write(ref _snapshot, refreshed);
    }

    private static string SerializeMerged(List<Member> members, int existingIndex, string key, JsonNode? updated)
    {
        var output = new List<Member>(members.Count + 1);
        foreach (Member member in members)
        {
            output.Add(member);
        }

        if (updated is null)
        {
            if (existingIndex >= 0)
            {
                output.RemoveAt(existingIndex);
            }
        }
        else
        {
            string serialized = SerializeValue(updated);
            if (existingIndex >= 0)
            {
                output[existingIndex] = output[existingIndex] with { ValueText = serialized, IsRaw = false };
            }
            else
            {
                output.Add(new Member(key, QuoteJsonString(key), serialized, IsRaw: false));
            }
        }

        if (output.Count == 0)
        {
            return "{}";
        }

        var builder = new StringBuilder();
        builder.Append("{\n");
        for (int i = 0; i < output.Count; i++)
        {
            Member member = output[i];
            if (i > 0)
            {
                builder.Append(",\n");
            }

            builder.Append("  ").Append(member.RawKey).Append(": ");
            string value = member.IsRaw ? member.ValueText : member.ValueText.Replace("\n", "\n  ", StringComparison.Ordinal);
            builder.Append(value);
        }

        builder.Append("\n}");
        return builder.ToString();
    }

    private static string SerializeValue(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer, ValueWriterOptions))
        {
            node.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static int FindMember(List<Member> members, string key)
    {
        for (int i = 0; i < members.Count; i++)
        {
            if (string.Equals(members[i].Key, key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<Member> ScanTopLevelMembers(string text)
    {
        var members = new List<Member>();
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        int index = SkipWhitespace(text, 0);
        index = SkipCharacter(text, index, '{');

        while (true)
        {
            index = SkipWhitespace(text, index);
            if (text[index] == '}')
            {
                break;
            }

            if (members.Count > 0)
            {
                index = SkipCharacter(text, index, ',');
                index = SkipWhitespace(text, index);
            }

            int keyStart = index;
            index = SkipString(text, index);
            string rawKey = text[keyStart..index];
            string key = DecodeJsonString(text, keyStart, index);
            index = SkipWhitespace(text, index);
            index = SkipCharacter(text, index, ':');
            index = SkipWhitespace(text, index);

            int valueStart = index;
            index = SkipValue(text, index);
            string rawValue = text[valueStart..index];

            if (indices.TryGetValue(key, out int existing))
            {
                members[existing] = members[existing] with { ValueText = rawValue };
            }
            else
            {
                indices[key] = members.Count;
                members.Add(new Member(key, rawKey, rawValue, IsRaw: true));
            }
        }

        return members;
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\r')
        {
            index++;
        }

        return index;
    }

    private static int SkipCharacter(string text, int index, char expected)
    {
        if (index >= text.Length || text[index] != expected)
        {
            throw new InvalidDataException($"Expected '{expected}' at position {index} in config.json.");
        }

        return index + 1;
    }

    private static int SkipString(string text, int index)
    {
        if (text[index] != '"')
        {
            throw new InvalidDataException($"Expected a JSON string at position {index} in config.json.");
        }

        index++;
        while (index < text.Length)
        {
            char c = text[index];
            if (c == '\\')
            {
                index += 2;
                continue;
            }

            index++;
            if (c == '"')
            {
                return index;
            }
        }

        throw new InvalidDataException("Unterminated JSON string in config.json.");
    }

    private static int SkipValue(string text, int index)
    {
        if (text[index] == '"')
        {
            return SkipString(text, index);
        }

        int depth = 0;
        while (index < text.Length)
        {
            char c = text[index];
            if (c == '"')
            {
                index = SkipString(text, index);
                if (depth == 0)
                {
                    return index;
                }

                continue;
            }

            if (c is '{' or '[')
            {
                depth++;
                index++;
                continue;
            }

            if (c is '}' or ']')
            {
                if (depth == 0)
                {
                    return index;
                }

                depth--;
                index++;
                if (depth == 0 && (c is '}' or ']'))
                {
                    return index;
                }

                continue;
            }

            if (depth == 0 && (c is ' ' or '\t' or '\n' or '\r' or ',' or '}' or ']'))
            {
                return index;
            }

            index++;
        }

        return index;
    }

    private static string DecodeJsonString(string text, int start, int end)
    {
        var builder = new StringBuilder(end - start);
        for (int i = start + 1; i < end - 1; i++)
        {
            char c = text[i];
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            i++;
            char escape = text[i];
            switch (escape)
            {
                case '"':
                    builder.Append('"');
                    break;
                case '\\':
                    builder.Append('\\');
                    break;
                case '/':
                    builder.Append('/');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    string hex = text.Substring(i + 1, 4);
                    builder.Append((char)int.Parse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
                    i += 4;
                    break;
            }
        }

        return builder.ToString();
    }

    private static string QuoteJsonString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private sealed record Member(string Key, string RawKey, string ValueText, bool IsRaw);
}
