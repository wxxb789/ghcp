using System.Text;
using System.Text.Json.Nodes;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// The Messages differential inputs: request fixtures, corpus and validator boundaries, handwritten
/// boundary, escaped-spelling and duplicate-key bodies, and single-node mutations of the handwritten ones.
/// </summary>
internal static class MessagesValidationBodies
{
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

    private static readonly Lazy<List<byte[]>> Cached = new(Bodies);

    private static readonly Lazy<List<byte[]>> CachedHandwritten = new(Mutated);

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
        // Escaped names and discriminators, marker and compact prefix, signatures, placeholders, cache_control.
        """{"m\u006fdel":"m\u0078","max_tokens":1,"system":"Y\u006fu are a helpful AI assistant tasked with summarizing conversations\nmore","messages":[{"role":"user","content":"__SUBAGENT_M\u0041RKER__{\"session_id\":\"s\",\"agent_id\":\"a\",\"agent_type\":\"t\"}"},{"role":"assistant","content":[{"type":"thinking","thinking":"a\nb","signature":"x\u0040y"},{"type":"thinking","thinking":"a","signature":"c\u006d1#"},{"type":"thinking","thinking":"a","signature":"a\/b"},{"type":"thinking","thinking":"Thinking\u002e..","signature":"s"},{"type":"thinking","thinking":"","signature":"s"},{"type":"thinking","thinking":"a","signature":""},{"type":"thinking","thinking":"a","signature":"a\\u0040"},{"type":"thinking","thinking":"a","signature":"\ud800@"}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":[{"type":"search_result","source":"s","title":"t","content":[{"type":"text","text":"x"}]},{"type":"text","text":"y","cache_control":{"type":"ephemeral","ttl":1}}]}],"cache_control":[1]}],"tools":[{"name":"t","input_schema":{},"cache_control":{}}],"tool_choice":{"type":"auto","disable_parallel_tool_use":true,"x":1},"context_management":{"a":1},"citations":[],"extra":{"__proto__":1,"b":2}}""",
        """{"model":"m","max_tokens":6.4e1,"temperature":0.1e1,"top_p":-0.0,"top_k":1E0,"thinking":{"type":"enabled","budget_tokens":1e3},"messages":[{"role":"user","content":"x"}]}""",
        """{"model":"m","max_tokens":1e400,"temperature":-1e400,"top_p":1e-400,"messages":[{"role":"user","content":"x"}]}""",
        """{"model":"m","max_tokens":9007199254740993,"messages":[{"role":"user","content":"x"}]}""",
        // Duplicate keys: root, nested, escaped, unicode-equivalent, equal and conflicting values, large objects.
        """{"model":"m","model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}]}""",
        """{"model":"m","mode\u006c":"n","max_tokens":1,"messages":[{"role":"user","content":"x"}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":[{"type":"text","text":"a","t\u0065xt":"b"}]}]}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"\u00e9":1,"é":2}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"\ud83d\ude00":1,"😀":2}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"\ud800":1,"\uD800":2}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"\ud800":1,"\udc00":2,"\ufffd":3}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"a/b":1,"a\/b":2}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"a01":1,"a02":2,"a03":3,"a04":4,"a05":5,"a06":6,"a07":7,"a08":8,"a09":9,"a10":10,"a11":11,"a12":12,"a13":13,"a14":14,"a15":15,"a16":16,"a17":17,"a18":18,"a\u00301":19}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":{"a01":1,"a02":2,"a03":3,"a04":4,"a05":5,"a06":6,"a07":7,"a08":8,"a09":9,"a10":10,"a11":11,"a12":12,"a13":13,"a14":14,"a15":15,"a16":16,"a17":17,"a18":18,"a19":19}}""",
        """{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"x"}],"x":[{"a":1},{"a":1,"a":2}]}""",
        """[{"a":1,"a":1}]""",
        """[]""",
        "\"text\"",
        "{",
        "{}{}",
        "",
    ];

    public static IReadOnlyList<byte[]> All => Cached.Value;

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

        // JsonNode cannot rewrite unpaired surrogates or duplicate keys, so those seeds are compared but not mutated.
        foreach (byte[] seed in seeds.Where(IsMutable))
        {
            JsonNode node = JsonNode.Parse(seed)!;
            Mutate(node, node, bodies);
        }

        return [.. bodies.DistinctBy(Convert.ToBase64String)];
    }

    private static bool IsMutable(byte[] seed) =>
        seed.AsSpan().IndexOf("\\ud"u8) < 0
        && JsonRewriteParser.Parse(seed, rejectDuplicateKeys: true) is { Success: true, Root.Kind: JsonRewriteNodeKind.ObjectValue };

    /// <summary>The handwritten bodies and their mutations: a set no later fixture changes.</summary>
    public static IReadOnlyList<byte[]> Handwritten => CachedHandwritten.Value;

    private static List<byte[]> Mutated()
    {
        List<byte[]> seeds = [.. HandwrittenBodies.Select(Encoding.UTF8.GetBytes)];
        List<byte[]> bodies = [.. seeds];
        foreach (byte[] seed in seeds.Where(IsMutable))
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
