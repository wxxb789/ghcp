using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

/// <summary>
/// The differential between the fail-fast probe and the issue-collecting walk it guards: over the Messages request
/// fixtures and corpus, handwritten boundary bodies and single-node mutations of the handwritten ones, the probe accepts
/// exactly when the walk reports nothing, and the validator answers with the walk's error bytes.
/// The expected body comes from the walk in this build, so the error-byte check proves that the probe never
/// changes which body is sent, not that the walk matches an earlier build. Facts are not compared here.
/// </summary>
public sealed class AnthropicMessagesRequestValidatorProbeTests
{
    /// <summary>Slices of the body set; each stays inside the per-test timeout.</summary>
    private const int Shards = 8;

    private static readonly string[] RequestFolders =
    [
        "AnthropicMessagesProtocol", Path.Combine("Corpus", "messages"), "MessagesCountTokens",
        "MessagesToResponses", "CopilotMessagesWire", "CrossWire", "ValidatorBoundaries",
    ];

    private static readonly string[] NonRequestSuffixes =
        [".meta.json", ".oracle.json", ".error.json", ".effects.json"];

    private static readonly string[] Replacements =
    [
        "null", "true", "0", "-1", "2.5", "9007199254740992", "1e400", "\"\"", "\"x\"", "\"tool\"", "\"custom\"",
        "{}", "[]", "[{}]", "{\"type\":\"text\",\"text\":\"t\"}",
    ];

    private static readonly Lazy<List<byte[]>> AllBodies = new(Bodies);

    private static readonly string[] HandwrittenBodies =
    [
        // Every block type in every position that takes it, so each rule gets mutated.
        """{"model":"m","max_tokens":16,"system":[{"type":"text","text":"s"}],"metadata":{"user_id":"u"},"stop_sequences":["x"],"stream":false,"temperature":1,"top_p":0.5,"top_k":2,"service_tier":"auto","thinking":{"type":"adaptive"},"output_config":{"effort":"high","format":{"type":"json_schema","schema":{},"name":"n","description":null,"strict":true}},"tools":[{"name":"t","description":"d","input_schema":{"type":"object"}},{"type":"web_search_20250305"}],"tool_choice":{"type":"tool","name":"t"},"messages":[{"role":"user","content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"x"}},{"type":"search_result","source":"s","title":"t","content":[{"type":"text","text":"x"}]},{"type":"tool_result","tool_use_id":"t","content":[{"type":"image","source":{"type":"base64","media_type":"image/gif","data":"x"}},{"type":"document","source":{}},{"type":"tool_reference","tool_name":"n"}],"is_error":false},{"type":"mcp_tool_result","tool_use_id":"m","content":"r"},{"type":"web_search_tool_result","tool_use_id":"w","content":{},"is_error":true},{"type":"document","source":{}}]},{"role":"assistant","content":[{"type":"thinking","thinking":"t","signature":"s"},{"type":"redacted_thinking","data":"d"},{"type":"tool_use","id":"i","name":"n","input":{}},{"type":"server_tool_use","id":"i","name":"n","input":{}},{"type":"mcp_tool_use","id":"i","name":"n","input":{},"server_name":"s"},{"type":"mcp_tool_result","tool_use_id":"m","content":"r"},{"type":"tool_search_tool_result","tool_use_id":"t","content":null}]},{"role":"system","content":[{"type":"text","text":"s"},{"type":"tool_addition","tool":{"type":"a","name":"n","server_name":"s"},"definition":{}},{"type":"tool_removal","tool":{"type":"a"}}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"\u0075ser","content":[{"type":"te\u0078t","text":""}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"tools":[{"name":"a\u0062","input_schema":{"type":"obj\u0065ct"}}],"tool_choice":{"type":"to\u006fl","name":"ab"}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"tools":[{"name":"ab","input_schema":{}}],"tool_choice":{"type":"tool","name":"a\u0063"}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"tools":[{"name":"\ud800","input_schema":{}}],"tool_choice":{"type":"tool","name":"\ud800"}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"tool_choice":{"type":"tool","name":"missing"}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":[{"type":"tool_reference","tool_name":"x"}]}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"system","content":[{"type":"tool_addition","tool":{"type":"a","name":"n","server_name":"s"},"definition":{}},{"type":"tool_removal","tool":{"type":"a"},"definition":1}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"thinking":{"type":"enabled","budget_tokens":1024},"output_config":{"effort":null,"format":{"type":"json_schema","schema":{}}},"output_format":null}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"output_format":{"type":"json_schema","schema":{},"a":1,"b":2}}""",
    ];

    [Test, NotInParallel, Timeout(10_000)]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    public async Task ProbeAgreesWithTheCollectingWalk(int shard, CancellationToken ct)
    {
        List<byte[]> bodies = AllBodies.Value;
        var mismatches = new List<string>();
        int cases = 0;
        int accepted = 0;
        int rejected = 0;
        for (int index = shard; index < bodies.Count; index += Shards)
        {
            byte[] body = bodies[index];
            JsonRewriteParseResult? parsed = AnthropicMessagesRequestValidator.ParseSyntax(body, "application/json");
            if (parsed is not { Success: true, Root.Kind: JsonRewriteNodeKind.ObjectValue })
            {
                continue;
            }

            foreach (AnthropicMessagesValidationMode mode in new[]
                { AnthropicMessagesValidationMode.Normal, AnthropicMessagesValidationMode.CountTokens })
            {
                foreach (bool accept in new[] { false, true })
                {
                    string param = mode == AnthropicMessagesValidationMode.CountTokens
                        ? AnthropicMessagesRequestValidator.CountTokensContext
                        : AnthropicMessagesRequestValidator.Context;
                    ProxyError? expected = AnthropicMessagesRequestValidator.CollectError(parsed.Root!, accept, mode, param);
                    bool probe = AnthropicMessagesRequestValidator.IsValidRoot(parsed.Root!, accept, mode);
                    ProxyError? actual = AnthropicMessagesRequestValidator
                        .ValidateSchema(body, "application/json", parsed, accept, mode).Error;
                    cases++;
                    accepted += expected is null ? 1 : 0;
                    rejected += expected is null ? 0 : 1;
                    bool sameError = expected is null
                        ? actual is null
                        : actual is not null
                            && AnthropicErrorEncoder.Encode(actual).AsSpan().SequenceEqual(AnthropicErrorEncoder.Encode(expected));
                    if ((probe != (expected is null) || !sameError) && mismatches.Count < 10)
                    {
                        mismatches.Add($"{mode} accept={accept} probe={probe}: {Encoding.UTF8.GetString(body)}");
                    }
                }
            }
        }

        Console.WriteLine($"VALIDATOR-PROBE-DIFFERENTIAL: shard={shard} cases={cases} accept={accepted} reject={rejected}");
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
        await Assert.That(accepted).IsGreaterThan(0);
        await Assert.That(rejected).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EscapedSpellingsReadTheSameFacts(CancellationToken ct)
    {
        const string body = """
            {"model":"m","max_tokens":1,"thinking":{"type":"en\u0061bled","budget_tokens":2},"output_config":{"effort":"h\u0069gh"},
             "system":"Y\u006fu are a helpful AI assistant tasked with summarizing conversations\nmore",
             "messages":[
              {"role":"\u0075ser","content":"__SUBAGENT_M\u0041RKER__{\"session_id\":\"s\",\"agent_id\":\"a\",\"agent_type\":\"t\"}"},
              {"role":"\u0061ssistant","content":[{"type":"thinking","thinking":"a\nb","signature":"x\u0040y"},{"type":"thinking","thinking":"a\nb","signature":"c\u006d1#"},{"type":"thinking","thinking":"a\nb","signature":"a\/b"},{"type":"thinking","thinking":"Thinking\u002e..","signature":"s"}]},
              {"role":"user","content":[{"type":"\u0069mage","source":{"type":"base64","media_type":"image/png","data":"x"}}]}]}
            """;
        AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestValidator
            .Validate(Encoding.UTF8.GetBytes(body), "application/json").Facts!;

        await Assert.That(facts.ThinkingEnabled).IsTrue();
        await Assert.That(facts.ThinkingBudgetTokens).IsEqualTo(2);
        await Assert.That(facts.Effort).IsEqualTo("high");
        await Assert.That(facts.CompactSystemPromptStart).IsTrue();
        await Assert.That(facts.HasMarker).IsTrue();
        await Assert.That(facts.ThinkingRemovedCount).IsEqualTo(3);
        await Assert.That(facts.FallbackVision).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static List<byte[]> Bodies()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        string[] paths = [.. RequestFolders
            .SelectMany(folder => Directory.GetFiles(Path.Combine(fixtures, folder), "*.json", SearchOption.AllDirectories))
            .Where(static path => !NonRequestSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.Ordinal)))];
        Array.Sort(paths, StringComparer.Ordinal);
        List<byte[]> bodies = [.. paths.Select(File.ReadAllBytes)];
        List<byte[]> seeds = [.. HandwrittenBodies.Select(Encoding.UTF8.GetBytes)];
        bodies.AddRange(seeds);

        // JsonNode cannot rewrite unpaired surrogates, so those seeds are compared but not mutated.
        foreach (byte[] seed in seeds.Where(static seed => seed.AsSpan().IndexOf("\\ud"u8) < 0))
        {
            JsonNode node = JsonNode.Parse(seed)!;
            Mutate(node, node, bodies);
        }

        return [.. bodies.DistinctBy(Convert.ToBase64String)];
    }

    /// <summary>Adds one body per (node, replacement) and per removed property or element.</summary>
    private static void Mutate(JsonNode root, JsonNode node, List<byte[]> bodies)
    {
        if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(static pair => pair.Key).ToList())
            {
                JsonNode? original = obj[key];
                int index = obj.IndexOf(key);
                obj.Remove(key);
                bodies.Add(Encoding.UTF8.GetBytes(root.ToJsonString()));
                obj.Insert(index, key, original);
                foreach (string replacement in Replacements)
                {
                    obj[key] = JsonNode.Parse(replacement);
                    bodies.Add(Encoding.UTF8.GetBytes(root.ToJsonString()));
                }

                obj[key] = original;
                if (original is not null)
                {
                    Mutate(root, original, bodies);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
            {
                JsonNode? original = array[index];
                array.RemoveAt(index);
                bodies.Add(Encoding.UTF8.GetBytes(root.ToJsonString()));
                array.Insert(index, original);
                foreach (string replacement in Replacements)
                {
                    array[index] = JsonNode.Parse(replacement);
                    bodies.Add(Encoding.UTF8.GetBytes(root.ToJsonString()));
                }

                array[index] = original;
                if (original is not null)
                {
                    Mutate(root, original, bodies);
                }
            }
        }
    }
}
