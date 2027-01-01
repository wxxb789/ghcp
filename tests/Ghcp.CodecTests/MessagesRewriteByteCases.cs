using System.Text;

namespace Ghcp.CodecTests;

/// <summary>
/// Messages request bodies for <see cref="MessagesRewriteBytesTests"/>: the S3 scenario with marker and
/// escaping variants, and small bodies that each isolate one marker or string shape.
/// </summary>
internal static class MessagesRewriteByteCases
{
    // The marker as it is spelled inside a JSON string token.
    private const string Marker = """__SUBAGENT_MARKER__{\"agent_id\":\"agent-1\",\"session_id\":\"sess-1\"}""";

    private const string S3Marker =
        """__SUBAGENT_MARKER__{\"agent_id\":\"bench-agent\",\"session_id\":\"bench-session\",\"agent_type\":\"task\"}""";

    public static IEnumerable<(string Name, byte[] Body)> All(string repoRoot)
    {
        string s3 = Encoding.UTF8.GetString(
            File.ReadAllBytes(Path.Combine(repoRoot, "bench", "scenarios", "s3", "request.json")));
        if (!s3.Contains(S3Marker, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("the S3 fixture no longer carries the expected marker");
        }

        yield return Small("s3", s3);
        yield return Small("s3-marker-absent", s3.Replace(S3Marker, "none", StringComparison.Ordinal));
        yield return Small("s3-marker-repeated", s3.Replace(S3Marker, S3Marker + " and " + S3Marker, StringComparison.Ordinal));
        yield return Small("s3-marker-escaped", s3.Replace("__SUBAGENT", """\u005f\u005fSUBAGENT""", StringComparison.Ordinal));
        yield return Small(
            "s3-marker-reminder-newlines",
            s3.Replace(S3Marker, $"""\n\n<system-reminder>\n{S3Marker}\n</system-reminder>\n\n tail \"q\" \\ \/ """, StringComparison.Ordinal));
        yield return Small(
            "s3-surrogate-js-whitespace",
            s3.Replace(S3Marker, $"""\ud800\u00a0\u2028\ufeff{S3Marker}\u3000\u2003\udc00 é 中 \ud83d\ude00""", StringComparison.Ordinal));
        yield return Small("s3-marker-only-block", s3.Replace("User turn 2:", Marker + "\"},{\"type\":\"text\",\"text\":\"User turn 2:", StringComparison.Ordinal));

        yield return Content("absent", """plain \"quoted\" \\ \/ \b\f\n\r\t \u0000 <tag> + é 中 😀 \ud83d\ude00""");
        yield return Content("present", $"before {Marker} after");
        yield return Content("at-start", $"{Marker} after");
        yield return Content("at-end", $"before {Marker}");
        yield return Content("newline-collapse", $"""before\n\n\n{Marker}\r\n\r\n\tafter""");
        yield return Content("reminder", $"""before \n<system-reminder>\n{Marker} note\n</system-reminder>\n after""");
        yield return Content("reminder-unclosed", $"before <system-reminder>{Marker} after");
        yield return Content("repeated", $"a {Marker} b {Marker} c");
        yield return Content("escaped-spelling", """x \u005f\u005fSUBAGENT_MARKER__{\"agent_id\":\"a\"} y""");
        yield return Content("escaped-text", $"""\"q\" \\ \/ \n é 中 😀 <&'+> \u0001 {Marker} \u007f \u2028 tail""");
        yield return Content("lone-surrogates", $"""\ud800 before {Marker} after \udc00""");
        yield return Content("lone-surrogate-in-payload", """x __SUBAGENT_MARKER__{\"agent_id\":\"\ud800\"} y""");
        yield return Content("js-whitespace", $"""a\u0009\u000b\u000c\u00a0\u1680\u2000\u200a\u202f\u205f{Marker}\u3000\ufeff\u2028\u2029b""");
        yield return Content("non-js-whitespace", $"""a\u0085\u180e\u200b{Marker}\u200b\u0085b""");
        yield return Content("malformed", "before __SUBAGENT_MARKER__{not json after");
        yield return Content("unterminated", """before __SUBAGENT_MARKER__{\"agent_id\":\"a\" after""");

        yield return Small("system-string", $$$"""{"model":"m","max_tokens":1,"system":"keep {{{Marker}}}","messages":[{"role":"user","content":"hi"}]}""");
        yield return Small("system-string-emptied", $$$"""{"model":"m","max_tokens":1,"system":" {{{Marker}}} ","messages":[{"role":"user","content":"hi"}]}""");
        yield return Small("system-blocks", $$$"""{"model":"m","max_tokens":1,"system":[{"type":"text","text":"{{{Marker}}}","cache_control":{"type":"ephemeral","ttl":"5m"}},{"type":"text","text":"keep {{{Marker}}}"}],"messages":[{"role":"user","content":"hi"}]}""");
        yield return Small("emptied-block", $$$"""{"model":"m","max_tokens":1,"messages":[{"role":"user","content":[{"type":"text","text":"keep"},{"type":"text","text":"{{{Marker}}}"}]}]}""");
        yield return Small("emptied-message", $$$"""{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"hi"},{"role":"user","content":" {{{Marker}}} "},{"role":"user","content":[{"type":"text","text":"{{{Marker}}}"}]}]}""");
        yield return Small("repeated-across", $$$"""{"model":"m","max_tokens":1,"system":"s {{{Marker}}}","messages":[{"role":"user","content":"one {{{Marker}}}"},{"role":"user","content":[{"type":"text","text":"two {{{Marker}}}"},{"type":"text","text":"two {{{Marker}}}"}]},{"role":"user","content":"one {{{Marker}}}"}]}""");
        yield return Small("tool-result", $$$"""{"model":"m","max_tokens":1,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":[{"type":"text","text":"{{{Marker}}}"}]}]}]}""");
        yield return Small("thinking-placeholder", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"Thinking...","signature":"sig"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-escaped-names", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"\u0074ype":"\u0074hinking","thinking":"\u0054hinking...","signature":"sig"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-kept", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"real \n é","signature":"abc\/def"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-empty", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"","signature":"sig"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-no-signature", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"real"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-signature-at", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"real","signature":"a\u0040b"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-signature-compaction", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"real","signature":"cm1\u0023x"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-lone-surrogate", """{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"\ud800","signature":"\udc00"},{"type":"text","text":"keep"}]},{"role":"user","content":"hi"}]}""");
        yield return Small("thinking-and-marker", $$$"""{"model":"m","max_tokens":1,"messages":[{"role":"assistant","content":[{"type":"thinking","thinking":"Thinking...","signature":""},{"type":"text","text":"a {{{Marker}}} b","cache_control":{"type":"ephemeral","ttl":"1h"}}]},{"role":"user","content":"hi"}]}""");
    }

    private static (string Name, byte[] Body) Content(string name, string text) =>
        Small(name, $$"""{"model":"m","max_tokens":1,"messages":[{"role":"user","content":"{{text}}"}]}""");

    private static (string Name, byte[] Body) Small(string name, string json) => (name, Encoding.UTF8.GetBytes(json));
}
