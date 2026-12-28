using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotSystemOneWire;

/// <summary>
/// ghc-proxy's Decisions -> System One translation policy (src/translator/decisions/policy.ts:1-158).
/// Runs only on the translated path, after model admission and before any inference call.
/// </summary>
public static class DecisionRequestPolicy
{
    public const int MaxSystemOneQuestions = 255;

    public static void AssertSupported(DecisionRequest payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Questions.Count > MaxSystemOneQuestions)
        {
            Unsupported(
                "unsupported_decisions_question_count",
                $"System One models accept at most {MaxSystemOneQuestions} questions.");
        }

        if (payload.SafetyIdentifier is not null)
        {
            Unsupported(
                "unsupported_decisions_safety_identifier",
                "safety_identifier is not supported by System One models.");
        }

        if (payload.PromptCacheKey is not null)
        {
            Unsupported(
                "unsupported_decisions_prompt_cache_key",
                "prompt_cache_key is not supported by System One models.");
        }

        if (payload.HasPromptCacheOptions)
        {
            Unsupported(
                "unsupported_decisions_prompt_cache_options",
                "prompt_cache_options is not supported by System One models.");
        }

        if (!payload.InputIsString)
        {
            foreach (DecisionInputItem item in payload.InputItems)
            {
                if (!item.IsMessage)
                {
                    Unsupported(
                        "unsupported_decisions_tool_item",
                        "Tool-call and tool-output evidence is not supported by System One models.");
                }

                AssertMessageSupported(item);
            }
        }

        foreach (DecisionQuestion question in payload.Questions.Questions)
        {
            AssertQuestionSupported(question);
        }
    }

    private static void AssertMessageSupported(DecisionInputItem message)
    {
        if (message.Phase is not null)
        {
            Unsupported(
                "unsupported_decisions_message_phase",
                "Message phase is not supported by System One models.");
        }

        if (message.ContentText is not null)
        {
            return;
        }

        foreach (DecisionContentPart part in message.ContentParts ?? [])
        {
            AssertPartSupported(part, message.Role ?? string.Empty);
        }
    }

    private static void AssertPartSupported(DecisionContentPart part, string role)
    {
        if (part.Kind == DecisionContentPart.ContentPartKind.InputImage)
        {
            Unsupported(
                "unsupported_decisions_image",
                "Image input is not supported by System One models.");
        }

        if (part.Kind == DecisionContentPart.ContentPartKind.InputText && part.HasPromptCacheBreakpoint)
        {
            Unsupported(
                "unsupported_decisions_prompt_cache_breakpoint",
                "Prompt cache breakpoints are not supported by System One models.");
        }

        if (part.Kind == DecisionContentPart.ContentPartKind.InputJson && role != "user")
        {
            Unsupported(
                "unsupported_decisions_json_role",
                "JSON input parts are supported only on user messages.");
        }

        if (role == "assistant")
        {
            if (part.Kind == DecisionContentPart.ContentPartKind.Refusal)
            {
                Unsupported(
                    "unsupported_decisions_assistant_refusal",
                    "Assistant refusal evidence is not supported by System One models.");
            }

            if (part.Kind != DecisionContentPart.ContentPartKind.OutputText)
            {
                Unsupported(
                    "unsupported_decisions_assistant_content",
                    "Assistant messages support only output_text content for System One models.");
            }

            return;
        }

        if (part.Kind is DecisionContentPart.ContentPartKind.OutputText or DecisionContentPart.ContentPartKind.Refusal)
        {
            Unsupported(
                "unsupported_decisions_message_content",
                "Output text and refusal parts are supported only on assistant messages.");
        }
    }

    private static void AssertQuestionSupported(DecisionQuestion question)
    {
        if (question.Kind == DecisionQuestion.QuestionKind.Choice)
        {
            AssertChoiceValuesUnique(question);
        }

        if (question.InstructionsText is not null)
        {
            return;
        }

        foreach (DecisionInstructionPart part in question.InstructionParts ?? [])
        {
            if (part.Kind == DecisionInstructionPart.InstructionPartKind.InputImage)
            {
                Unsupported(
                    "unsupported_decisions_image",
                    "Image input is not supported by System One models.");
            }

            if (part.Kind == DecisionInstructionPart.InstructionPartKind.InputText && part.HasPromptCacheBreakpoint)
            {
                Unsupported(
                    "unsupported_decisions_prompt_cache_breakpoint",
                    "Prompt cache breakpoints are not supported by System One models.");
            }
        }
    }

    private static void AssertChoiceValuesUnique(DecisionQuestion question)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (DecisionChoiceOption choice in question.Choices)
        {
            if (!seen.Add(choice.CanonicalKey))
            {
                Unsupported("invalid_decisions_choice", "Duplicate choice values are not supported.");
            }
        }
    }

    private static void Unsupported(string kind, string message) =>
        throw new ProxyErrorException(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            400,
            message,
            Code: kind));

    internal static ProxyErrorException UnsupportedInput(string message) =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            400,
            message,
            Code: "unsupported_decisions_input_item"));
}
