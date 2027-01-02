using System.Globalization;
using System.Text;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>Everything one validation answers, as text: the 400 bytes, or every fact.</summary>
internal static class MessagesValidationOutcome
{
    public static string Of(byte[] body)
    {
        var text = new StringBuilder();
        foreach (AnthropicMessagesValidationMode mode in new[]
            { AnthropicMessagesValidationMode.Normal, AnthropicMessagesValidationMode.CountTokens })
        {
            foreach (bool accept in new[] { false, true })
            {
                AnthropicMessagesValidationResult result =
                    AnthropicMessagesRequestValidator.Validate(body, "application/json", accept, mode);
                if (result.Error is { } error)
                {
                    text.Append(error.HttpStatus).Append(' ')
                        .Append(Convert.ToBase64String(AnthropicErrorEncoder.Encode(error))).Append(';');
                }
                else
                {
                    Append(text, result.Facts!);
                }
            }
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, AnthropicMessagesRequestFacts facts)
    {
        object?[] values =
        [
            facts.Model, facts.HadBom, facts.StreamTrue, facts.HasMarker, facts.Marker?.SessionId, facts.Marker?.AgentId,
            facts.Marker?.AgentType, facts.OutputFormatPresent, facts.OutputFormatNull, facts.OutputConfigPresent,
            facts.OutputConfigFormatPresent, facts.EffectiveFormatState, facts.FormatStrictPresent,
            facts.FormatDescriptionPresent, facts.FormatNamePresent, facts.EffectiveOutputConfigPresent,
            facts.EffortPresent, facts.EffortNull, facts.Effort, facts.ThinkingEnabled, facts.ThinkingAdaptive,
            facts.ThinkingPresent, facts.ThinkingBudgetTokens, facts.HasTools, facts.FallbackVision,
            facts.CompactSystemPromptStart, facts.TemperaturePresent, facts.Temperature, facts.TopPPresent,
            facts.TopP, facts.MaxTokens, facts.CitationsPresent, facts.ThinkingRemovedCount,
            facts.CacheControlSanitizedCount, facts.SearchResultFlattenedCount,
            facts.GenericFacts.GetValue(string.Empty, JsonRewriteMessagesProducers.OutputFormatFactName),
            facts.GenericFacts.GetValue(string.Empty, JsonRewriteMessagesProducers.OutputConfigPresentFactName),
        ];
        foreach (object? value in values)
        {
            text.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('|');
        }

        text.Append(';');
    }
}
