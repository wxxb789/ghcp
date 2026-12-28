using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.Decisions;

/// <summary>Serializes the translated public Decisions response in the reference field order.</summary>
public static class DecisionsResponseWriter
{
    public static byte[] Write(DecisionResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("answers");
            writer.WriteStartArray();
            foreach (DecisionAnswer answer in response.Answers)
            {
                WriteAnswer(writer, answer);
            }

            writer.WriteEndArray();
            writer.WritePropertyName("model");
            JsJsonWriter.WriteString(writer, response.Model);
            writer.WritePropertyName("usage");
            WriteUsage(writer, response.Usage);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteAnswer(Utf8JsonWriter writer, DecisionAnswer answer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("type");
        switch (answer.Kind)
        {
            case DecisionAnswer.AnswerKind.Predicate:
                JsJsonWriter.WriteString(writer, "predicate");
                writer.WritePropertyName("name");
                WriteNullableString(writer, answer.Name);
                writer.WritePropertyName("probability");
                JsJsonWriter.WriteNumber(writer, answer.Probability);
                break;
            case DecisionAnswer.AnswerKind.Choice:
                JsJsonWriter.WriteString(writer, "choice");
                writer.WritePropertyName("name");
                WriteNullableString(writer, answer.Name);
                writer.WritePropertyName("choice");
                if (answer.ChoiceIsBoolean)
                {
                    writer.WriteBooleanValue(answer.ChoiceBoolean);
                }
                else
                {
                    JsJsonWriter.WriteString(writer, answer.ChoiceString ?? string.Empty);
                }

                writer.WritePropertyName("confidence");
                JsJsonWriter.WriteNumber(writer, answer.Confidence);
                writer.WritePropertyName("probabilities");
                writer.WriteStartArray();
                foreach (DecisionChoiceProbability probability in answer.ChoiceProbabilities)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("value");
                    if (probability.IsBoolean)
                    {
                        writer.WriteBooleanValue(probability.BooleanValue);
                    }
                    else
                    {
                        JsJsonWriter.WriteString(writer, probability.StringValue ?? string.Empty);
                    }

                    writer.WritePropertyName("probability");
                    JsJsonWriter.WriteNumber(writer, probability.Probability);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case DecisionAnswer.AnswerKind.Score:
                JsJsonWriter.WriteString(writer, "score");
                writer.WritePropertyName("name");
                WriteNullableString(writer, answer.Name);
                writer.WritePropertyName("score");
                JsJsonWriter.WriteNumber(writer, answer.Score);
                writer.WritePropertyName("confidence");
                JsJsonWriter.WriteNumber(writer, answer.Confidence);
                writer.WritePropertyName("probabilities");
                writer.WriteStartArray();
                foreach (DecisionScoreProbability probability in answer.ScoreProbabilities)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("value");
                    writer.WriteNumberValue(probability.Value);
                    writer.WritePropertyName("label");
                    JsJsonWriter.WriteString(writer, probability.Label);
                    writer.WritePropertyName("probability");
                    JsJsonWriter.WriteNumber(writer, probability.Probability);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case DecisionAnswer.AnswerKind.Box:
                JsJsonWriter.WriteString(writer, "box");
                writer.WritePropertyName("name");
                WriteNullableString(writer, answer.Name);
                writer.WritePropertyName("box");
                writer.WriteStartObject();
                writer.WritePropertyName("top");
                JsJsonWriter.WriteNumber(writer, answer.BoxTop ?? 0);
                writer.WritePropertyName("bottom");
                JsJsonWriter.WriteNumber(writer, answer.BoxBottom ?? 0);
                writer.WritePropertyName("left");
                JsJsonWriter.WriteNumber(writer, answer.BoxLeft ?? 0);
                writer.WritePropertyName("right");
                JsJsonWriter.WriteNumber(writer, answer.BoxRight ?? 0);
                writer.WriteEndObject();
                writer.WritePropertyName("confidence");
                if (answer.BoxConfidence is { } boxConfidence)
                {
                    JsJsonWriter.WriteNumber(writer, boxConfidence);
                }
                else
                {
                    writer.WriteNullValue();
                }

                break;
            default:
                JsJsonWriter.WriteString(writer, "refusal");
                writer.WritePropertyName("name");
                WriteNullableString(writer, answer.Name);
                break;
        }

        writer.WriteEndObject();
    }

    private static void WriteUsage(Utf8JsonWriter writer, DecisionUsage usage)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("input_tokens");
        writer.WriteNumberValue(usage.InputTokens);
        writer.WritePropertyName("input_tokens_details");
        writer.WriteStartObject();
        writer.WritePropertyName("cached_tokens");
        writer.WriteNumberValue(usage.CachedTokens);
        writer.WritePropertyName("cache_write_tokens");
        writer.WriteNumberValue(usage.CacheWriteTokens);
        writer.WriteEndObject();
        writer.WritePropertyName("output_tokens");
        writer.WriteNumberValue(usage.OutputTokens);
        writer.WritePropertyName("output_tokens_details");
        writer.WriteStartObject();
        writer.WritePropertyName("reasoning_tokens");
        writer.WriteNumberValue(usage.ReasoningTokens);
        writer.WriteEndObject();
        writer.WritePropertyName("total_tokens");
        writer.WriteNumberValue(usage.TotalTokens);
        writer.WriteEndObject();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsJsonWriter.WriteString(writer, value);
        }
    }
}
