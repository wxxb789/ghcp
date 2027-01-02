using System.Text;

namespace Ghcp.CodecTests;

/// <summary>Request bodies for the Goal 0025 C3 base-head byte and error comparison.</summary>
internal static class ResponsesRewriteByteCases
{
    private const string Marker = "__SUBAGENT_MARKER__{\\\"agent_id\\\":\\\"a\\\",\\\"session_id\\\":\\\"s\\\"}";

    public static IEnumerable<(string Name, byte[] Body)> All(string repositoryRoot)
    {
        yield return ("s7", File.ReadAllBytes(Path.Combine(repositoryRoot, "bench", "scenarios", "s7", "request.json")));
        int index = 0;
        foreach (string body in Valid())
        {
            yield return ($"valid-{index++:00}", Encoding.UTF8.GetBytes(body));
        }

        index = 0;
        foreach (string body in Invalid())
        {
            yield return ($"invalid-{index++:00}", Encoding.UTF8.GetBytes(body));
        }
    }

    private static string Input(string items) => """{"model":"gpt-4.1","input":""" + items + "}";

    private static string Message(string content) =>
        """{"type":"message","role":"user","content":""" + content + "}";

    private static string Part(string text) => """{"type":"input_text","text":""" + "\"" + text + "\"}";

    private static string Tools(string tools) => """{"model":"gpt-4.1","input":"hi","tools":[""" + tools + "]}";

    private static IEnumerable<string> Valid()
    {
        // Marker text absent, present, repeated and escaped.
        yield return Input("[" + Message("\"plain\"") + "]");
        yield return Input("\"hello " + Marker + "\"");
        yield return Input("\"" + Marker + "\"");
        yield return """{"model":"gpt-4.1","instructions":"a """ + Marker + """ b","input":"hi"}""";
        yield return """{"model":"gpt-4.1","instructions":""" + "\"" + Marker + "\"" + ""","input":"hi"}""";
        yield return Input("[" + Message("\"one " + Marker + " two " + Marker + "\"") + "]");
        yield return Input("[" + Message("\"x \\u005f_SUBAGENT_MARKER__{\\\"agent_id\\\":\\\"a\\\"} y\"") + "]");
        yield return Input("[" + Message("\"x __SUBAGENT_M\\u0041RKER__{\\\"agent_id\\\":\\\"a\\\"}\"") + "]");
        yield return Input("[" + Message("\"x \\\\u005f_SUBAGENT_MARKER__{} y\"") + "]");
        yield return Input("[" + Message("\"ctl \\u0001 \\u00e9 \\ud83d\\ude00 \\/ no marker\"") + "]");

        // Newline collapse, reminders and JavaScript whitespace.
        yield return Input("[" + Message("\"<system-reminder>r</system-reminder>\\n<system-reminder>\\n" + Marker + "\\n</system-reminder>\\ntail\"") + "]");
        yield return Input("[" + Message("\"head\\u00a0\\u2028\\ufeff" + Marker + "\\u3000\\u000b tail\"") + "]");
        yield return Input("[" + Message("\"head\u00a0\u2028" + Marker + "\u3000 tail\"") + "]");
        yield return Input("[" + Message("\"head\\u0085" + Marker + "\\u180e tail\"") + "]");
        yield return Input("[" + Message("\"  \\n " + Marker + " \\t \"") + "]");
        yield return Input("[" + Message("\"__SUBAGENT_MARKER__ {not json}\"") + "]");
        yield return Input("[" + Message("\"__SUBAGENT_MARKER__{\\\"agent_id\\\":\\\"a\\\"\"") + "]");

        // Unpaired surrogates stay on the UTF-16 path.
        yield return Input("[" + Message("\"lone \\ud800 " + Marker + " end\"") + "]");
        yield return Input("[" + Message("\"" + Marker + " \\udc00\"") + "]");
        yield return Input("[" + Message("\"lone \\ud800 only\"") + "]");

        // Client-sent empties survive; emptied parts and items go.
        yield return Input("[" + Message("\"\"") + "," + Message("[]") + "," + Message("[" + Part(string.Empty) + "]") + "]");
        yield return Input("[" + Message("[" + Part(Marker) + "," + Part("keep") + "]") + "," + Message("[" + Part(Marker) + "]") + "]");
        yield return Input("[" + Message("\"" + Marker + "\"") + "," + Message("\"stays\"") + """,{"type":"item_reference","id":"x"}]""");
        yield return Input("""[{"type":"function_call","call_id":"c","name":"f","arguments":"{}"},{"type":"function_call_output","call_id":"c","output":[{"type":"input_text","text":"__SUBAGENT_MARKER__{}"}]},{"type":"reasoning","summary":[],"encrypted_content":""},{"role":"user","content":""" + "\"" + Marker + "\"" + "}]");

        // Tool normalization.
        yield return Tools("""{"type":"function","name":"f","strict":null}""");
        yield return Tools("""{"type":"function","name":"f","strict":null,"parameters":null}""");
        yield return Tools("""{"type":"function","name":"f","strict":true,"parameters":{"title":"t","type":"object"},"description":"d"}""");
        yield return Tools("""{"strict":false,"parameters":{"type":"object","properties":{"title":{"type":"string","default":1},"id":{"enum":[{"title":"keep"}],"const":{"id":1}}},"$defs":{"format":{"format":"x"}},"required":["id"]},"type":"function","name":"f"}""");
        yield return Tools("""{"type":"function","name":"f","parameters":{"anyOf":[{"title":"a"},{"type":"string"},[{"id":1}]],"properties":[{"title":1}],"items":{"examples":[1],"x":1.50e+3}}}""");
        yield return Tools("""{ "type" : "function" , "name" : "f" , "strict" : null , "parameters" : { "type" : "object" , "properties" : { "a" : { "type" : "string" } } } }""");
        yield return Tools("""{ "type" : "function" , "name" : "f" , "parameters" : { "keep" : { "a" : [ 1 , 2 ] } , "ti\u0074le" : "x" , "n\u00e9\/<>" : { "default" : 0 , "b" : "\u0041+" } } }""");
        yield return Tools("""{"type":"function","name":"f","parameters":{"t\ud83d\ude00":{"title":1},"z":"\ud800"},"strict":null}""");
        yield return Tools("""{"type":"function","name":"f","parameters":{"type":"object"}},{"type":"web_search"},{"type":"custom","name":"apply_patch"},{"type":"function","name":"g","parameters":{"$schema":"s"}}""");
        yield return Tools("""{"\u0074ype":"func\u0074ion","name":"f","\u0073trict":null}""");

        // Other fields the scan reads through string comparisons.
        yield return """{"model":"gpt-4.1","input":[{"type":"mess\u0061ge","role":"assistant","content":[{"type":"output_text","text":"x"}],"phase":"commentary"},{"type":"compaction","id":"c","encrypted_content":"e"},{"type":"message","role":"user","content":[{"type":"input_image","file_id":"f"}]}],"text":{"format":{"type":"json_object"}},"store":true,"stream":null,"max_output_tokens":1}""";
        yield return """{"model":"gpt-4.1","input":"hi","tool_choice":{"type":"function","name":"f"},"tools":[{"type":"function","name":"f"}],"metadata":{"b":"1","2":"x"},"include":["a"],"context_management":[{"type":"compaction","compact_threshold":5}],"reasoning":{"effort":"low","summary":"auto"}}""";
    }

    private static IEnumerable<string> Invalid()
    {
        yield return "{}";
        yield return "[]";
        yield return "{";
        yield return """{"model":"gpt-4.1","model":"x"}""";
        yield return """{"model":"","input":5,"instructions":1,"temperature":3,"top_p":"x","max_output_tokens":1.5,"max_tool_calls":-1,"stream":"y","store":1,"service_tier":"z","truncation":1,"user":2}""";
        yield return Input("[5,null,{},{\"type\":\"\"},{\"type\":5}]");
        yield return Input("""[{"type":"message","role":"nobody","content":[{"type":"input_text"},{"type":"input_image"},{"type":"input_file","file_data":"d"},{"type":"input_image","detail":"x","prompt_cache_breakpoint":{"mode":"y"}},{"type":"other"},{}]}]""");
        yield return Input("""[{"type":"function_call","call_id":"","name":1},{"type":"function_call_output","call_id":"","output":[{"type":"input_file"},7],"status":"x"},{"type":"reasoning","summary":[{"type":"bad"},1]},{"type":"compaction"},{"type":"item_reference"},{"type":"mystery"},{"type":"function_call_output","output":5}]""");
        yield return Input("[" + Message("5") + "," + Message("{}") + "," + Message("[5]") + "]");
        yield return """{"model":"gpt-4.1","tools":[1,{"type":""},{"type":"function"},{"type":"function","name":"f","parameters":5,"strict":"x"},{}],"tool_choice":{"type":"allowed_tools","mode":"x","tools":[1]}}""";
        yield return """{"model":"gpt-4.1","tool_choice":"sometimes"}""";
        yield return """{"model":"gpt-4.1","tool_choice":{"type":"mcp"}}""";
        yield return """{"model":"gpt-4.1","tool_choice":{"type":"function","name":"g"},"tools":[{"type":"function","name":"f"}]}""";
        yield return """{"model":"gpt-4.1","tool_choice":{"type":"custom","name":"f"},"tools":[{"type":"function","name":"f"}],"top_k":1,"previous_response_id":"p","conversation":"c"}""";
        yield return """{"model":"gpt-4.1","conversation":{},"prompt":{"id":"","variables":1},"text":{"format":{"type":"json_schema"},"verbosity":"x"},"reasoning":{"effort":"x"},"context_management":[{}],"include":[""],"metadata":{"a":1,"0":2},"stream_options":{"include_obfuscation":1},"prompt_cache_options":{"mode":"x","ttl":"1h"},"background":1,"parallel_tool_calls":"x"}""";
        yield return Input("[" + string.Join(',', Enumerable.Repeat("{\"type\":\"message\",\"role\":1}", 60)) + "]");
    }
}
