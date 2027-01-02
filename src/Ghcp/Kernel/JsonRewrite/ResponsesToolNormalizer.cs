using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// <see cref="JsonRewriteResponsesProducers.NormalizeTool"/> over the tool's own bytes: the same
/// output without parsing the tool into a tree. The tree producer stays the authority for the DOM
/// engine and for the inputs <see cref="CanHandle"/> refuses.
/// </summary>
internal static class ResponsesToolNormalizer
{
    private const int StackNameLength = 256;

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 1024,
    };

    private static readonly byte[] ApplyPatchTool =
        System.Text.Encoding.UTF8.GetBytes(JsonRewriteResponsesProducers.ApplyPatchToolJson);

    /// <summary>
    /// False for an object that repeats a key the producer reads, and for text that may hold a
    /// surrogate escape (an unpaired one has no UTF-8 form).
    /// </summary>
    public static bool CanHandle(ReadOnlySpan<byte> tool)
    {
        if (tool.IndexOf("\\ud"u8) >= 0 || tool.IndexOf("\\uD"u8) >= 0)
        {
            return false;
        }

        var reader = new Utf8JsonReader(tool, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return true;
        }

        int seen = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            int bit = reader.ValueTextEquals("type"u8) ? 1
                : reader.ValueTextEquals("name"u8) ? 2
                : reader.ValueTextEquals("strict"u8) ? 4
                : reader.ValueTextEquals("parameters"u8) ? 8
                : 0;
            if ((seen & bit) != 0)
            {
                return false;
            }

            seen |= bit;
            reader.Read();
            reader.Skip();
        }

        return true;
    }

    /// <summary>
    /// False when the tool is unchanged. Otherwise the result is <paramref name="replacement"/> when it
    /// is not empty, and what was written to <paramref name="writer"/> when it is.
    /// <paramref name="changed"/> is scratch space for the offsets of the containers to re-emit.
    /// </summary>
    public static bool TryNormalize(
        ReadOnlySpan<byte> tool,
        RequestFacts? facts,
        Utf8JsonWriter writer,
        HashSet<int> changed,
        out ReadOnlyMemory<byte> replacement)
    {
        replacement = default;
        var reader = new Utf8JsonReader(tool, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        changed.Clear();
        bool function = false;
        bool custom = false;
        bool applyPatchName = false;
        ReadOnlySpan<byte> strict = default;
        bool strictNull = false;
        bool parametersChanged = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isType = reader.ValueTextEquals("type"u8);
            bool isName = reader.ValueTextEquals("name"u8);
            bool isStrict = reader.ValueTextEquals("strict"u8);
            bool isParameters = reader.ValueTextEquals("parameters"u8);
            reader.Read();
            if (isType && reader.TokenType == JsonTokenType.String)
            {
                function = reader.ValueTextEquals("function"u8);
                custom = reader.ValueTextEquals("custom"u8);
            }
            else if (isName && reader.TokenType == JsonTokenType.String)
            {
                applyPatchName = reader.ValueTextEquals("apply_patch"u8);
            }

            if (isParameters)
            {
                parametersChanged = FindChanges(ref reader, namedContainer: false, changed);
                continue;
            }

            bool nullValue = reader.TokenType == JsonTokenType.Null;
            ReadOnlySpan<byte> value = ReadValue(tool, ref reader);
            if (isStrict)
            {
                strict = value;
                strictNull = nullValue;
            }
        }

        if (custom && applyPatchName && facts is not null
            && string.Equals(facts.GetValue(string.Empty, JsonRewriteResponsesProducers.ApplyPatchEnabledFact), "true", StringComparison.Ordinal))
        {
            replacement = ApplyPatchTool;
            return true;
        }

        if (!function || (!parametersChanged && !strictNull))
        {
            return false;
        }

        reader = new Utf8JsonReader(tool, ReaderOptions);
        reader.Read();
        writer.WriteStartObject();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("strict"u8))
            {
                reader.Read();
                reader.Skip();
                continue;
            }

            bool isParameters = reader.ValueTextEquals("parameters"u8);
            WriteName(writer, ref reader);
            reader.Read();
            if (isParameters)
            {
                WriteSchema(writer, tool, ref reader, namedContainer: false, changed);
            }
            else
            {
                writer.WriteRawValue(ReadValue(tool, ref reader), skipInputValidation: true);
            }
        }

        if (!strict.IsEmpty && !strictNull)
        {
            writer.WritePropertyName("strict"u8);
            writer.WriteRawValue(strict, skipInputValidation: true);
        }

        writer.WriteEndObject();
        return true;
    }

    private static ReadOnlySpan<byte> ReadValue(ReadOnlySpan<byte> source, scoped ref Utf8JsonReader reader)
    {
        int start = (int)reader.TokenStartIndex;
        reader.Skip();
        return source[start..(int)reader.BytesConsumed];
    }

    // One pass over the schema: records every container that loses an annotation somewhere inside.
    // A named container's keys are the client's own names, so none of them is an annotation.
    private static bool FindChanges(ref Utf8JsonReader reader, bool namedContainer, HashSet<int> changed)
    {
        int start = (int)reader.TokenStartIndex;
        bool found = false;
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                found |= FindChanges(ref reader, namedContainer: false, changed);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool literal = false;
                bool named = false;
                if (!namedContainer)
                {
                    if (IsAnnotation(ref reader))
                    {
                        found = true;
                        reader.Read();
                        reader.Skip();
                        continue;
                    }

                    literal = IsLiteralContainer(ref reader);
                    named = IsNamedContainer(ref reader);
                }

                reader.Read();
                if (literal)
                {
                    reader.Skip();
                }
                else
                {
                    found |= FindChanges(ref reader, named && reader.TokenType == JsonTokenType.StartObject, changed);
                }
            }
        }

        if (found)
        {
            changed.Add(start);
        }

        return found;
    }

    private static void WriteSchema(
        Utf8JsonWriter writer,
        ReadOnlySpan<byte> source,
        scoped ref Utf8JsonReader reader,
        bool namedContainer,
        HashSet<int> changed)
    {
        if (!changed.Contains((int)reader.TokenStartIndex))
        {
            writer.WriteRawValue(ReadValue(source, ref reader), skipInputValidation: true);
            return;
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            writer.WriteStartArray();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                WriteSchema(writer, source, ref reader, namedContainer: false, changed);
            }

            writer.WriteEndArray();
            return;
        }

        writer.WriteStartObject();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool literal = false;
            bool named = false;
            if (!namedContainer)
            {
                if (IsAnnotation(ref reader))
                {
                    reader.Read();
                    reader.Skip();
                    continue;
                }

                literal = IsLiteralContainer(ref reader);
                named = IsNamedContainer(ref reader);
            }

            WriteName(writer, ref reader);
            reader.Read();
            if (literal)
            {
                writer.WriteRawValue(ReadValue(source, ref reader), skipInputValidation: true);
            }
            else
            {
                WriteSchema(writer, source, ref reader, named && reader.TokenType == JsonTokenType.StartObject, changed);
            }
        }

        writer.WriteEndObject();
    }

    // The writer re-escapes the decoded name, as it does for a tree property.
    private static void WriteName(Utf8JsonWriter writer, ref Utf8JsonReader reader)
    {
        if (!reader.ValueIsEscaped)
        {
            writer.WritePropertyName(reader.ValueSpan);
            return;
        }

        int length = reader.ValueSpan.Length;
        byte[]? rented = length > StackNameLength ? ArrayPool<byte>.Shared.Rent(length) : null;
        Span<byte> name = rented ?? stackalloc byte[StackNameLength];
        writer.WritePropertyName(name[..reader.CopyString(name)]);
        if (rented is not null)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool IsAnnotation(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("$schema"u8) || reader.ValueTextEquals("$id"u8)
        || reader.ValueTextEquals("id"u8) || reader.ValueTextEquals("title"u8)
        || reader.ValueTextEquals("format"u8) || reader.ValueTextEquals("default"u8)
        || reader.ValueTextEquals("example"u8) || reader.ValueTextEquals("examples"u8)
        || reader.ValueTextEquals("deprecated"u8) || reader.ValueTextEquals("readOnly"u8)
        || reader.ValueTextEquals("writeOnly"u8) || reader.ValueTextEquals("contentEncoding"u8)
        || reader.ValueTextEquals("contentMediaType"u8);

    private static bool IsLiteralContainer(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("enum"u8) || reader.ValueTextEquals("const"u8);

    private static bool IsNamedContainer(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("properties"u8) || reader.ValueTextEquals("$defs"u8)
        || reader.ValueTextEquals("definitions"u8) || reader.ValueTextEquals("patternProperties"u8)
        || reader.ValueTextEquals("dependentSchemas"u8);
}
