using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotDecisionsWire;

/// <summary>
/// Builds the native /v1/decisions upstream request: the public payload unchanged except the resolved
/// model id and the question placeholders (src/translator/decisions/native.ts:33-63).
/// </summary>
public static class NativeDecisionRequestBuilder
{
    public static ReadOnlyMemory<byte> Build(
        ReadOnlyMemory<byte> rawBody,
        DecisionRequest request,
        string resolvedModel,
        NativeDecisionPlaceholders.Plan plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(rawBody, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            throw new ProxyErrorException(ProxyError.Internal("validated decisions request did not parse"));
        }

        var replacements = new List<(int Start, int End, byte[] Bytes)>();
        JsonRewriteNode? modelNode = root.FindProperty("model");
        if (modelNode is null)
        {
            throw new ProxyErrorException(ProxyError.Internal("validated decisions request has no model"));
        }

        replacements.Add((modelNode.Start, modelNode.End, JsonRewriteNode.EncodeString(resolvedModel)));
        JsonRewriteNode? questionsNode = root.FindProperty("questions");
        if (questionsNode is { Kind: JsonRewriteNodeKind.Array })
        {
            List<JsonRewriteNode> questions = questionsNode.Elements ?? [];
            for (int index = 0; index < questions.Count && index < plan.Names.Count; index++)
            {
                string? placeholder = plan.Names[index];
                if (placeholder is null)
                {
                    continue;
                }

                JsonRewriteNode question = questions[index];
                JsonRewriteNode? nameNode = question.FindProperty("name");
                if (nameNode is not null)
                {
                    replacements.Add((nameNode.Start, nameNode.End, JsonRewriteNode.EncodeString(placeholder)));
                }
                else
                {
                    byte[] inserted = BuildNameProperty(placeholder);
                    int position = question.End - 1;
                    replacements.Add((position, position, inserted));
                }
            }
        }

        return NativeDecisionPlaceholders.Splice(parsed.Source, replacements);
    }

    private static byte[] BuildNameProperty(string placeholder)
    {
        byte[] encoded = JsonRewriteNode.EncodeString(placeholder);
        byte[] prefix = ",\"name\":"u8.ToArray();
        byte[] result = new byte[prefix.Length + encoded.Length];
        prefix.CopyTo(result, 0);
        encoded.CopyTo(result, prefix.Length);
        return result;
    }
}
