using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

/// <summary>
/// ghc-proxy's upstream error normalizer for the System One path of /decisions and /systemone
/// (src/translator/decisions/errors.ts:1-338): bounded body/message/details, status type,
/// safe tokens, question/component path mapping and retry-after only.
/// </summary>
public static class DecisionErrorNormalizer
{
    public const int MaxErrorMessage = 500;
    public const int MaxErrorDetails = 20;
    public const int MaxErrorBody = 64_000;

    public static ProxyError NormalizeDecisions(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter,
        IReadOnlyList<DecisionRequestMap.QuestionMapping>? questions)
    {
        return Normalize(status, rawBody, fallbackMessage, retryAfter, new DeciderMapper(questions));
    }

    public static ProxyError NormalizeSystemOne(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter)
    {
        return Normalize(status, rawBody, fallbackMessage, retryAfter, SystemOneMapper.Instance);
    }

    private static ProxyError Normalize(
        int status,
        string rawBody,
        string fallbackMessage,
        string? retryAfter,
        Mapper mapper)
    {
        ArgumentNullException.ThrowIfNull(rawBody);
        ArgumentNullException.ThrowIfNull(fallbackMessage);

        string? parsedError = null;
        string errorMessage = fallbackMessage;
        string? param = null;
        string? code = null;
        var details = new List<NormalizedDetail>();

        string raw = rawBody.Length > MaxErrorBody ? string.Empty : rawBody;
        if (raw.Length > 0 && raw.Length <= MaxErrorBody)
        {
            JsonRewriteParseResult parsed = Parse(raw);
            if (parsed.Success && parsed.Root is { Kind: JsonRewriteNodeKind.ObjectValue } root)
            {
                parsedError = "root";
                JsonRewriteNode? structured = root.FindProperty("error");
                if (structured is { Kind: JsonRewriteNodeKind.ObjectValue } error)
                {
                    errorMessage = BoundMessage(error.FindProperty("message"), fallbackMessage);
                    if (TryString(error.FindProperty("param"), out string? rawParam))
                    {
                        param = mapper.MapStructuredParam(rawParam!);
                    }

                    if (TryString(error.FindProperty("code"), out string? rawCode) && IsSafeToken(rawCode!))
                    {
                        code = rawCode;
                    }
                }
                else if (TryString(root.FindProperty("detail"), out string? detail))
                {
                    (string mappedMessage, string? mappedParam) = mapper.MapDetailString(detail!);
                    errorMessage = BoundMessageValue(mappedMessage, fallbackMessage);
                    param = mappedParam;
                }
                else
                {
                    JsonRewriteNode? detailArray = root.FindProperty("detail");
                    if (detailArray is { Kind: JsonRewriteNodeKind.Array })
                    {
                        (details, string? firstPath) = ReadValidationDetails(detailArray, mapper, fallbackMessage);
                        param = firstPath;
                        code = "upstream_validation_error";
                    }
                    else if (detailArray is { Kind: JsonRewriteNodeKind.ObjectValue } detailObject)
                    {
                        errorMessage = BoundMessage(detailObject.FindProperty("message"), fallbackMessage);
                    }
                }
            }
        }

        _ = parsedError;
        string type = ErrorTypeForStatus(status);
        byte[] normalized = EncodeNormalized(errorMessage, type, param, code, details);
        List<ProxyErrorDetail>? proxyDetails = null;
        if (details.Count > 0)
        {
            proxyDetails = new List<ProxyErrorDetail>(details.Count);
            foreach (NormalizedDetail detail in details)
            {
                proxyDetails.Add(new ProxyErrorDetail([detail.Path], detail.Message, detail.Code));
            }
        }

        return new ProxyError(
            ProxyErrorKind.UpstreamError,
            status,
            errorMessage,
            Param: param,
            Code: code,
            Details: proxyDetails,
            RetryAfter: retryAfter,
            UpstreamBody: normalized);
    }

    private static JsonRewriteParseResult Parse(string raw)
    {
        try
        {
            return JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(raw), rejectDuplicateKeys: false);
        }
        catch (Exception ex) when (ex is EncoderFallbackException or ArgumentException or JsonException)
        {
            return JsonRewriteParseResult.Fail(JsonRewriteParseFailure.Malformed, ex.Message);
        }
    }

    private static (List<NormalizedDetail> Details, string? FirstPath) ReadValidationDetails(
        JsonRewriteNode detailArray,
        Mapper mapper,
        string fallbackMessage)
    {
        var details = new List<NormalizedDetail>();
        int count = 0;
        foreach (JsonRewriteNode item in detailArray.Elements ?? [])
        {
            if (count >= MaxErrorDetails)
            {
                break;
            }

            if (item.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            count++;
            string? path = mapper.MapDetailPath(item.FindProperty("loc"));
            string message = BoundMessage(item.FindProperty("msg"), fallbackMessage);
            string? detailCode = TryString(item.FindProperty("type"), out string? type) && IsSafeToken(type!)
                ? type
                : null;
            details.Add(new NormalizedDetail(path ?? "body", message, detailCode));
        }

        string? firstPath = details.Find(static detail => detail.Path != "body")?.Path;
        return (details, firstPath);
    }

    private static byte[] EncodeNormalized(
        string message,
        string type,
        string? param,
        string? code,
        IReadOnlyList<NormalizedDetail> details)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("error");
            writer.WriteStartObject();
            writer.WritePropertyName("message");
            JsJsonWriter.WriteString(writer, message);
            writer.WritePropertyName("type");
            JsJsonWriter.WriteString(writer, type);
            if (!string.IsNullOrEmpty(param))
            {
                writer.WritePropertyName("param");
                JsJsonWriter.WriteString(writer, param);
            }

            if (!string.IsNullOrEmpty(code))
            {
                writer.WritePropertyName("code");
                JsJsonWriter.WriteString(writer, code);
            }

            if (details.Count > 0)
            {
                writer.WritePropertyName("details");
                writer.WriteStartArray();
                foreach (NormalizedDetail detail in details)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("path");
                    JsJsonWriter.WriteString(writer, detail.Path);
                    writer.WritePropertyName("message");
                    JsJsonWriter.WriteString(writer, detail.Message);
                    if (!string.IsNullOrEmpty(detail.Code))
                    {
                        writer.WritePropertyName("code");
                        JsJsonWriter.WriteString(writer, detail.Code);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string ErrorTypeForStatus(int status) =>
        status switch
        {
            401 => "authentication_error",
            403 => "permission_error",
            404 => "not_found_error",
            408 => "timeout_error",
            429 => "rate_limit_error",
            529 => "overloaded_error",
            >= 500 => "server_error",
            _ => "invalid_request_error",
        };

    private static string BoundMessage(JsonRewriteNode? node, string fallback) =>
        TryString(node, out string? value) ? BoundMessageValue(value!, fallback) : fallback;

    private static string BoundMessageValue(string value, string fallback)
    {
        if (IsBlank(value))
        {
            return fallback;
        }

        return value.Length > MaxErrorMessage ? string.Concat(value.AsSpan(0, MaxErrorMessage), "…") : value;
    }

    private static bool IsBlank(string value)
    {
        foreach (char character in value)
        {
            if (!IsJsWhitespace(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJsWhitespace(char value) =>
        value is '\u0009' or '\u000A' or '\u000B' or '\u000C' or '\u000D' or '\u0020' or '\u00A0'
            or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF'
        || (value is >= '\u2000' and <= '\u200A');

    private static bool TryString(JsonRewriteNode? node, out string? value)
    {
        value = null;
        return node is { Kind: JsonRewriteNodeKind.StringValue }
            && node.TryGetString(out value)
            && value is not null;
    }

    private static bool IsSafeToken(string value)
    {
        if (value.Length is < 1 or > 64)
        {
            return false;
        }

        foreach (char character in value)
        {
            bool safe = char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or ':' or '-';
            if (!safe)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNumeric(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNativeParam(string value)
    {
        bool baseMatch = value == "state" || value == "questions"
            || (value.StartsWith("state.", StringComparison.Ordinal) && value.Length > 6
                && value.Length - 6 <= 240 && value.AsSpan(6).IndexOfAny('\r', '\n') < 0)
            || (value.StartsWith("questions.", StringComparison.Ordinal) && value.Length > 10
                && value.Length - 10 <= 240 && value.AsSpan(10).IndexOfAny('\r', '\n') < 0);
        return baseMatch;
    }

    private static string? MapQuestionPath(IReadOnlyList<object>? location, IReadOnlyList<DecisionRequestMap.QuestionMapping>? questions)
    {
        if (questions is null || location is null)
        {
            return null;
        }

        int questionIndex = IndexOfString(location, "questions", 0);
        if (questionIndex < 0)
        {
            return null;
        }

        if (questionIndex + 1 >= location.Count || location[questionIndex + 1] is not string key)
        {
            return null;
        }

        int mappingIndex = -1;
        for (int index = 0; index < questions.Count; index++)
        {
            if (string.Equals(questions[index].Key, key, StringComparison.Ordinal))
            {
                mappingIndex = index;
                break;
            }
        }

        if (mappingIndex < 0)
        {
            return null;
        }

        DecisionRequestMap.QuestionMapping mapping = questions[mappingIndex];
        int criteriaIndex = IndexOfString(location, "criteria", questionIndex + 2);
        object? criterion = criteriaIndex >= 0 && criteriaIndex + 1 < location.Count
            ? location[criteriaIndex + 1]
            : null;
        if (criterion is string criterionKey)
        {
            if (mapping.ChoiceValues.Count > 0)
            {
                for (int choiceIndex = 0; choiceIndex < mapping.ChoiceValues.Count; choiceIndex++)
                {
                    if (string.Equals(mapping.ChoiceValues[choiceIndex].Key, criterionKey, StringComparison.Ordinal))
                    {
                        return $"questions[{mappingIndex}].choices[{choiceIndex}]";
                    }
                }
            }

            if (mapping.ScoreLabels.Count > 0 && IsNumeric(criterionKey))
            {
                if (int.TryParse(criterionKey, NumberStyles.None, CultureInfo.InvariantCulture, out int levelIndex)
                    && levelIndex < mapping.ScoreLabels.Count)
                {
                    return $"questions[{mappingIndex}].levels[{levelIndex}]";
                }
            }
        }

        return $"questions[{mappingIndex}]";
    }

    private static int IndexOfString(IReadOnlyList<object> items, string value, int start)
    {
        for (int index = start; index < items.Count; index++)
        {
            if (items[index] is string text && string.Equals(text, value, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static List<object>? LocationOf(JsonRewriteNode? node)
    {
        if (node is not { Kind: JsonRewriteNodeKind.Array })
        {
            return null;
        }

        var segments = new List<object>();
        foreach (JsonRewriteNode item in node.Elements ?? [])
        {
            if (item.Kind == JsonRewriteNodeKind.StringValue && item.TryGetString(out string? text) && text is not null)
            {
                segments.Add(text);
            }
            else if (item.Kind == JsonRewriteNodeKind.Number
                && item.TryGetNumber(out double number)
                && double.IsFinite(number)
                && number == Math.Truncate(number)
                && number >= 0)
            {
                segments.Add((int)number);
            }
            else
            {
                segments.Add(item);
            }
        }

        return segments;
    }

    private static string? NativeDetailPath(JsonRewriteNode? node)
    {
        if (node is not { Kind: JsonRewriteNodeKind.Array })
        {
            return null;
        }

        List<JsonRewriteNode> elements = node.Elements ?? [];
        int start = -1;
        for (int index = 0; index < elements.Count; index++)
        {
            if (elements[index].Kind == JsonRewriteNodeKind.StringValue
                && elements[index].TryGetString(out string? segment)
                && segment is "questions" or "state")
            {
                start = index;
                break;
            }
        }

        if (start < 0 || elements.Count - start > 20)
        {
            return null;
        }

        var parts = new List<string>();
        for (int index = start; index < elements.Count; index++)
        {
            JsonRewriteNode part = elements[index];
            if (part.Kind == JsonRewriteNodeKind.StringValue && part.TryGetString(out string? text) && text is not null)
            {
                if (text.Length > 240)
                {
                    return null;
                }

                parts.Add(text);
            }
            else if (part.Kind == JsonRewriteNodeKind.Number
                && part.TryGetNumber(out double number)
                && double.IsFinite(number)
                && number == Math.Truncate(number)
                && number >= 0
                && number <= 9_007_199_254_740_991d)
            {
                parts.Add(((long)number).ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                return null;
            }
        }

        string path = string.Join(".", parts);
        return IsNativeParam(path) ? path : null;
    }

    private static string? FindDecisionDetailKey(string detail)
    {
        const string marker = "question \"";
        int start = detail.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int index = start + marker.Length;
        if (index + 1 >= detail.Length || detail[index] != 'q')
        {
            return null;
        }

        int digitsStart = index + 1;
        int cursor = digitsStart;
        while (cursor < detail.Length && detail[cursor] is >= '0' and <= '9')
        {
            cursor++;
        }

        if (cursor == digitsStart || cursor >= detail.Length || detail[cursor] != '"')
        {
            return null;
        }

        return detail[index..cursor];
    }

    private static string? FindNativeDetailKey(string detail)
    {
        const string marker = "question \"";
        int start = detail.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int contentStart = start + marker.Length;
        int cursor = contentStart;
        while (cursor < detail.Length && detail[cursor] is not ('"' or '\r' or '\n'))
        {
            cursor++;
        }

        if (cursor >= detail.Length || detail[cursor] != '"')
        {
            return null;
        }

        int length = cursor - contentStart;
        if (length is < 1 or > 200)
        {
            return null;
        }

        return detail[contentStart..cursor];
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return index < 0
            ? text
            : string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }

    private sealed record NormalizedDetail(string Path, string Message, string? Code);

    private abstract class Mapper
    {
        public abstract string? MapStructuredParam(string value);

        public abstract (string Message, string? Param) MapDetailString(string detail);

        public abstract string? MapDetailPath(JsonRewriteNode? location);
    }

    private sealed class DeciderMapper(IReadOnlyList<DecisionRequestMap.QuestionMapping>? questions) : Mapper
    {
        public override string? MapStructuredParam(string value)
        {
            if (!IsSafeToken(value))
            {
                return null;
            }

            if (value == "state")
            {
                return "input";
            }

            if (!value.StartsWith("questions.", StringComparison.Ordinal))
            {
                return null;
            }

            return MapQuestionPath(value.Split('.'), questions);
        }

        public override (string Message, string? Param) MapDetailString(string detail)
        {
            string? key = FindDecisionDetailKey(detail);
            string? param = key is null ? null : MapQuestionPath(["questions", key], questions);
            string message = detail.StartsWith("invalid TypeSafe request: ", StringComparison.Ordinal)
                ? "invalid decisions request: " + detail["invalid TypeSafe request: ".Length..]
                : detail;
            if (key is not null && param is not null)
            {
                message = ReplaceFirst(message, $"question \"{key}\"", param);
            }

            return (message, param);
        }

        public override string? MapDetailPath(JsonRewriteNode? location) =>
            MapQuestionPath(LocationOf(location), questions);
    }

    private sealed class SystemOneMapper : Mapper
    {
        public static SystemOneMapper Instance { get; } = new();

        public override string? MapStructuredParam(string value) => IsNativeParam(value) ? value : null;

        public override (string Message, string? Param) MapDetailString(string detail)
        {
            string? key = FindNativeDetailKey(detail);
            return (detail, key is null ? null : $"questions.{key}");
        }

        public override string? MapDetailPath(JsonRewriteNode? location) => NativeDetailPath(location);
    }
}
