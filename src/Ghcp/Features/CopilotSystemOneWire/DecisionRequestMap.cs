using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

/// <summary>
/// ghc-proxy's Decisions -> System One request mapping (src/translator/decisions/mapping.ts:49-203):
/// synthetic qN/cN keys, choice/score criteria, instructions join and state message translation.
/// </summary>
public static class DecisionRequestMap
{
    public sealed record ChoiceMapping(string Key, bool IsBoolean, bool BooleanValue, string? StringValue);

    public sealed record QuestionMapping(
        string Key,
        string? Name,
        DecisionQuestion.QuestionKind Kind,
        IReadOnlyList<ChoiceMapping> ChoiceValues,
        IReadOnlyList<string> ScoreLabels);

    public sealed class TranslationResult
    {
        internal TranslationResult(byte[] upstreamRequest, IReadOnlyList<QuestionMapping> questions)
        {
            UpstreamRequest = upstreamRequest;
            Questions = questions;
        }

        public ReadOnlyMemory<byte> UpstreamRequest { get; }

        public IReadOnlyList<QuestionMapping> Questions { get; }
    }

    public static TranslationResult Build(DecisionRequest payload, string model)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var buffer = new ArrayBufferWriter<byte>(256);
        var questions = new List<QuestionMapping>(payload.Questions.Count);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("model");
            JsJsonWriter.WriteString(writer, model);
            writer.WritePropertyName("state");
            WriteState(writer, payload);
            writer.WritePropertyName("questions");
            writer.WriteStartObject();
            for (int index = 0; index < payload.Questions.Questions.Count; index++)
            {
                DecisionQuestion question = payload.Questions.Questions[index];
                var mapping = TranslateQuestion(writer, question, index);
                questions.Add(mapping);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return new TranslationResult(buffer.WrittenSpan.ToArray(), questions);
    }

    private static QuestionMapping TranslateQuestion(Utf8JsonWriter writer, DecisionQuestion question, int index)
    {
        string key = DecisionQuestionSet.KeyFor(index);
        writer.WritePropertyName(key);
        writer.WriteStartObject();
        switch (question.Kind)
        {
            case DecisionQuestion.QuestionKind.Predicate:
                writer.WritePropertyName("type");
                JsJsonWriter.WriteString(writer, "noul");
                writer.WritePropertyName("instructions");
                JsJsonWriter.WriteString(writer, RenderInstructions(question));
                return new QuestionMapping(key, question.Name, question.Kind, Array.Empty<ChoiceMapping>(), Array.Empty<string>());
            case DecisionQuestion.QuestionKind.Choice:
                {
                    writer.WritePropertyName("type");
                    JsJsonWriter.WriteString(writer, "choice");
                    writer.WritePropertyName("instructions");
                    JsJsonWriter.WriteString(writer, RenderInstructions(question));
                    writer.WritePropertyName("criteria");
                    writer.WriteStartObject();
                    var choiceValues = new List<ChoiceMapping>(question.Choices.Count);
                    for (int choiceIndex = 0; choiceIndex < question.Choices.Count; choiceIndex++)
                    {
                        DecisionChoiceOption choice = question.Choices[choiceIndex];
                        string choiceKey = "c" + choiceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string label = LabelOf(choice);
                        string rendered = choice.Description is null
                            ? label
                            : string.Concat(label, ": ", choice.Description);
                        writer.WritePropertyName(choiceKey);
                        JsJsonWriter.WriteString(writer, rendered);
                        choiceValues.Add(new ChoiceMapping(
                            choiceKey, choice.IsBoolean, choice.BooleanValue, choice.StringValue));
                    }

                    writer.WriteEndObject();
                    return new QuestionMapping(key, question.Name, question.Kind, choiceValues, Array.Empty<string>());
                }
            default:
                {
                    writer.WritePropertyName("type");
                    JsJsonWriter.WriteString(writer, "score");
                    writer.WritePropertyName("instructions");
                    JsJsonWriter.WriteString(writer, RenderInstructions(question));
                    writer.WritePropertyName("criteria");
                    writer.WriteStartArray();
                    var labels = new List<string>(question.Levels.Count);
                    foreach (DecisionLevel level in question.Levels)
                    {
                        string rendered = level.Description is null
                            ? level.Label
                            : string.Concat(level.Label, ": ", level.Description);
                        JsJsonWriter.WriteString(writer, rendered);
                        labels.Add(level.Label);
                    }

                    writer.WriteEndArray();
                    return new QuestionMapping(key, question.Name, question.Kind, Array.Empty<ChoiceMapping>(), labels);
                }
        }
    }

    private static string RenderInstructions(DecisionQuestion question)
    {
        if (question.InstructionsText is not null)
        {
            return question.InstructionsText;
        }

        var parts = new List<string>();
        foreach (DecisionInstructionPart part in question.InstructionParts ?? [])
        {
            switch (part.Kind)
            {
                case DecisionInstructionPart.InstructionPartKind.InputJson:
                    parts.Add(JsJsonWriter.Stringify(part.JsonDataRaw.Span));
                    break;
                case DecisionInstructionPart.InstructionPartKind.InputImage:
                    throw DecisionRequestPolicy.UnsupportedInput("Image input is not supported by System One models.");
                default:
                    parts.Add(part.Text ?? string.Empty);
                    break;
            }
        }

        return string.Join("\n\n", parts);
    }

    private static void WriteState(Utf8JsonWriter writer, DecisionRequest payload)
    {
        if (payload.InputIsString)
        {
            JsJsonWriter.WriteString(writer, payload.InputText ?? string.Empty);
            return;
        }

        writer.WriteStartArray();
        foreach (DecisionInputItem item in payload.InputItems)
        {
            if (!item.IsMessage)
            {
                throw DecisionRequestPolicy.UnsupportedInput(
                    "Tool-call evidence is not supported by System One models.");
            }

            writer.WriteStartObject();
            writer.WritePropertyName("role");
            JsJsonWriter.WriteString(writer, item.Role ?? string.Empty);
            writer.WritePropertyName("content");
            if (item.ContentText is not null)
            {
                JsJsonWriter.WriteString(writer, item.ContentText);
            }
            else
            {
                writer.WriteStartArray();
                foreach (DecisionContentPart part in item.ContentParts ?? [])
                {
                    WritePart(writer, part);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WritePart(Utf8JsonWriter writer, DecisionContentPart part)
    {
        switch (part.Kind)
        {
            case DecisionContentPart.ContentPartKind.InputJson:
                writer.WriteStartObject();
                writer.WritePropertyName("type");
                JsJsonWriter.WriteString(writer, "input_json");
                writer.WritePropertyName("data");
                JsJsonWriter.WriteValue(writer, part.JsonDataRaw.Span);
                writer.WriteEndObject();
                break;
            case DecisionContentPart.ContentPartKind.InputImage:
                throw DecisionRequestPolicy.UnsupportedInput("Image input is not supported by System One models.");
            case DecisionContentPart.ContentPartKind.Refusal:
                throw DecisionRequestPolicy.UnsupportedInput("Refusal evidence is not supported by System One models.");
            default:
                writer.WriteStartObject();
                writer.WritePropertyName("type");
                JsJsonWriter.WriteString(writer, part.TypeName);
                writer.WritePropertyName("text");
                JsJsonWriter.WriteString(writer, part.Text ?? string.Empty);
                writer.WriteEndObject();
                break;
        }
    }

    private static string LabelOf(DecisionChoiceOption choice)
    {
        if (choice.IsBoolean)
        {
            return choice.BooleanValue ? "true" : "false";
        }

        var buffer = new ArrayBufferWriter<byte>(32);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsJsonWriter.WriteString(writer, choice.StringValue ?? string.Empty);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
