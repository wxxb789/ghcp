using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public static partial class OpenAiResponsesRequestDecoder
{
    private static void AddHistoricalDescriptors(List<ParsedItem> items, Dictionary<string, ToolDescriptor> declared)
    {
        foreach (ParsedItem item in items)
        {
            if (item is not ParsedCall call)
            {
                continue;
            }

            string key = ToolKey(call.IsCustom, call.Name, call.Namespace);
            if (declared.ContainsKey(key))
            {
                continue;
            }

            declared[key] = new ToolDescriptor
            {
                Key = key,
                Custom = call.IsCustom,
                Name = call.Name,
                Namespace = call.Namespace,
                Parameters = call.IsCustom ? CustomInputSchema : DefaultFunctionParameters,
                Current = false,
            };
        }
    }

    private static bool ContainsImage(List<ParsedItem> items)
    {
        foreach (ParsedItem item in items)
        {
            if (item is ParsedMessage message && message.Turn.Parts.Any(static part => part is ConversationPart.ImagePart))
            {
                return true;
            }

            if (item is ParsedOutput output && output.Content.Any(static part => part is ConversationPart.ImagePart))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasParallelBatch(List<ParsedItem> items)
    {
        int consecutive = 0;
        foreach (ParsedItem item in items)
        {
            if (item is ParsedCall)
            {
                consecutive++;
                if (consecutive > 1)
                {
                    return true;
                }

                continue;
            }

            consecutive = 0;
        }

        return false;
    }

    private static ConversationTurn[] BuildTurns(
        string? instructions,
        List<ParsedItem> items,
        AliasRegistry aliases,
        Dictionary<string, ToolDescriptor> descriptors)
    {
        var turns = new List<ConversationTurn>();
        if (instructions is not null)
        {
            turns.Add(new ConversationTurn(
                ConversationRole.System,
                [new ConversationPart.TextPart(ConversationText.FromOwned(instructions))]));
        }

        var unresolved = new Dictionary<string, ParsedCall>(StringComparer.Ordinal);
        var pendingCalls = new List<ParsedCall>();
        var resolved = new HashSet<string>(StringComparer.Ordinal);

        void FlushCalls()
        {
            if (pendingCalls.Count == 0)
            {
                return;
            }

            var parts = new List<ConversationPart>(pendingCalls.Count);
            foreach (ParsedCall call in pendingCalls)
            {
                string alias = aliases.AliasFor(ToolKey(call.IsCustom, call.Name, call.Namespace));
                parts.Add(new ConversationPart.ToolCallPart(
                    ConversationText.FromOwned(call.CallId),
                    ConversationText.FromOwned(alias),
                    ConversationJson.FromOwned(call.ArgumentsBytes))
                {
                    ArgumentsText = ConversationText.FromOwned(call.ArgumentsText),
                });
            }

            turns.Add(new ConversationTurn(ConversationRole.Assistant, [.. parts]));
            pendingCalls.Clear();
        }

        foreach (ParsedItem item in items)
        {
            if (item is ParsedMessage message)
            {
                if (unresolved.Count > 0)
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        "A message appeared before all parallel tool calls were resolved.");
                }

                FlushCalls();
                turns.Add(message.Turn);
                continue;
            }

            if (item is ParsedCall call)
            {
                if (unresolved.Count > 0 && pendingCalls.Count == 0)
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        "A new tool call appeared before the prior parallel batch was resolved.");
                }

                string key = ToolKey(call.IsCustom, call.Name, call.Namespace);
                if (!descriptors.ContainsKey(key))
                {
                    throw TranslationFail(
                        "invalid_function_call_history",
                        $"Tool call {call.Name} has no resolvable descriptor.");
                }

                unresolved[call.CallId] = call;
                pendingCalls.Add(call);
                continue;
            }

            var output = (ParsedOutput)item;
            FlushCalls();
            if (!unresolved.TryGetValue(output.CallId, out ParsedCall? matched))
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} has no matching function call.");
            }

            if (resolved.Contains(output.CallId))
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} was provided more than once.");
            }

            if (matched.IsCustom != output.IsCustom)
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} does not match its call type.");
            }

            if (output.Namespace is not null && output.Namespace != matched.Namespace)
            {
                throw TranslationFail(
                    "unsupported_namespace",
                    $"Tool output {output.CallId} used a different namespace than its call.");
            }

            if (output.Name is not null && output.Name != matched.Name)
            {
                throw TranslationFail(
                    "invalid_function_call_history",
                    $"Tool output {output.CallId} used a different tool name than its call.");
            }

            turns.Add(new ConversationTurn(
                ConversationRole.User,
                [new ConversationPart.ToolResultPart(ConversationText.FromOwned(output.CallId), output.Content)]));
            unresolved.Remove(output.CallId);
            resolved.Add(output.CallId);
        }

        if (unresolved.Count > 0)
        {
            throw TranslationFail("invalid_function_call_history", "The request ended with unresolved function calls.");
        }

        FlushCalls();
        return [.. turns];
    }
}
