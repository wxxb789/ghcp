using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

internal static partial class OpenAiChatRequestScanner
{
    private static ContentInfo ParseContent(ref RequestFactsScanner scanner, ref ScanState state, ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return new ContentInfo { IsNull = true };
            case JsonTokenType.String:
                {
                    AnalyzeTextToken(ref reader, out bool strippedEmpty, out SubagentMarkerPayload? marker);
                    return new ContentInfo { Emptied = strippedEmpty, Marker = marker };
                }
            case JsonTokenType.StartArray:
                {
                    bool hasContent = false;
                    bool hasImage = false;
                    SubagentMarkerPayload? firstMarker = null;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            return new ContentInfo
                            {
                                Emptied = !hasContent,
                                HasImage = hasImage,
                                Marker = firstMarker,
                            };
                        }

                        PartInfo part = ParseContentPart(ref scanner, ref state, ref reader);
                        if (part.HasContent)
                        {
                            hasContent = true;
                        }

                        if (part.HasImage)
                        {
                            hasImage = true;
                        }

                        if (part.Marker is not null)
                        {
                            firstMarker ??= part.Marker;
                        }
                    }

                    throw new JsonException("truncated content array");
                }
            default:
                state.SchemaValid = false;
                scanner.SkipValue(ref reader);
                return new ContentInfo { Emptied = true };
        }
    }

    private static PartInfo ParseContentPart(ref RequestFactsScanner scanner, ref ScanState state, ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            state.SchemaValid = false;
            scanner.SkipValue(ref reader);
            return new PartInfo { HasContent = true };
        }

        bool hasType = false;
        bool typeText = false;
        bool typeImage = false;
        bool hasText = false;
        bool textString = false;
        bool textStrippedEmpty = false;
        SubagentMarkerPayload? textMarker = null;
        bool hasImageUrl = false;
        bool imageUrlValid = false;

        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                break;
            }

            bool isType = reader.ValueTextEquals("type"u8);
            bool isText = reader.ValueTextEquals("text"u8);
            bool isImageUrl = reader.ValueTextEquals("image_url"u8);
            string? extraName = null;
            if (!isType && !isText && !isImageUrl)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isType)
            {
                hasType = true;
                if (reader.TokenType == JsonTokenType.String)
                {
                    typeText = reader.ValueTextEquals("text"u8);
                    typeImage = reader.ValueTextEquals("image_url"u8);
                    state.FallbackVision |= typeImage || IsVisionType(ref reader);
                }
                else
                {
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isText)
            {
                hasText = true;
                if (reader.TokenType == JsonTokenType.String)
                {
                    textString = true;
                    AnalyzeTextToken(ref reader, out textStrippedEmpty, out textMarker);
                }
                else
                {
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isImageUrl)
            {
                hasImageUrl = true;
                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    ValidateImageUrl(ref scanner, ref state, ref reader, out imageUrlValid);
                }
                else
                {
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*].content[*]." + extraName);
            }

            if (extraName == "content" && !state.FallbackVision)
            {
                ScanVisionContent(ref scanner, ref reader, ref state.FallbackVision);
            }
            else
            {
                scanner.SkipValue(ref reader);
            }
        }

        bool textBranch = hasType && typeText && hasText && textString;
        bool imageBranch = hasType && typeImage && hasImageUrl && imageUrlValid;
        if (!textBranch && !imageBranch)
        {
            state.SchemaValid = false;
        }

        if (typeImage)
        {
            return new PartInfo { HasContent = true, HasImage = true };
        }

        if (typeText && textString)
        {
            return new PartInfo { HasContent = !textStrippedEmpty, Marker = textMarker };
        }

        return new PartInfo { HasContent = true };
    }

    private static bool IsVisionType(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String
        && (reader.ValueTextEquals("image"u8) || reader.ValueTextEquals("image_url"u8) || reader.ValueTextEquals("input_image"u8));

    private static void ScanVisionContent(ref RequestFactsScanner scanner, ref Utf8JsonReader reader, ref bool hasVision)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                ScanVisionContent(ref scanner, ref reader, ref hasVision);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartObject)
        {
            int mark = scanner.Mark();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                bool isType = reader.ValueTextEquals("type"u8);
                bool isContent = reader.ValueTextEquals("content"u8);
                scanner.ClaimPropertyName(mark, ref reader);
                ReadNext(ref reader);
                hasVision |= isType && IsVisionType(ref reader);
                if (isContent && !hasVision)
                {
                    ScanVisionContent(ref scanner, ref reader, ref hasVision);
                }
                else
                {
                    scanner.SkipValue(ref reader);
                }
            }

            scanner.Restore(mark);
        }
    }

    private static void ValidateImageUrl(
        ref RequestFactsScanner scanner,
        ref ScanState state,
        ref Utf8JsonReader reader,
        out bool valid)
    {
        bool hasUrl = false;
        bool urlString = false;
        bool hasDetail = false;
        bool detailValid = true;
        int mark = scanner.Mark();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                scanner.Restore(mark);
                valid = hasUrl && urlString && (!hasDetail || detailValid);
                return;
            }

            bool isUrl = reader.ValueTextEquals("url"u8);
            bool isDetail = reader.ValueTextEquals("detail"u8);
            string? extraName = null;
            if (!isUrl && !isDetail)
            {
                extraName = JsonWireString.Decode(ref reader);
            }

            scanner.ClaimPropertyName(mark, ref reader);
            ReadNext(ref reader);
            if (isUrl)
            {
                hasUrl = true;
                urlString = reader.TokenType == JsonTokenType.String;
                if (!urlString)
                {
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (isDetail)
            {
                hasDetail = true;
                detailValid = reader.TokenType == JsonTokenType.String
                    && (reader.ValueTextEquals("low"u8)
                        || reader.ValueTextEquals("high"u8)
                        || reader.ValueTextEquals("auto"u8));
                if (!detailValid)
                {
                    scanner.SkipValue(ref reader);
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                AddLossyEffect(ref state, "lossy_field_ignored:messages[*].content[*].image_url." + extraName);
            }

            scanner.SkipValue(ref reader);
        }

        throw new JsonException("truncated image_url object");
    }

    private static void AnalyzeTextToken(
        ref Utf8JsonReader reader,
        out bool strippedEmpty,
        out SubagentMarkerPayload? marker)
    {
        marker = null;
        ReadOnlySpan<byte> raw = reader.ValueSpan;
        if (raw.IsEmpty)
        {
            strippedEmpty = true;
            return;
        }

        if (raw.IndexOf((byte)'\\') >= 0 || raw.IndexOf(SubagentMarkerText.PrefixUtf8) >= 0)
        {
            string text = JsonWireString.Decode(ref reader);
            string stripped = SubagentMarkerText.Strip(text, out marker);
            strippedEmpty = stripped.Length == 0;
            return;
        }

        strippedEmpty = false;
    }

}
