using System.Text;
using Ghcp.Features.MessagesCountTokens;

namespace Ghcp.CodecTests;

/// <summary>
/// `JsToText` through the real `ParameterTokens` path: array-valued tool-schema `type` and array-valued
/// `enum` items follow JavaScript `String(array)` semantics (`null` elements join as empty strings and every
/// element boundary keeps its comma), while a top-level `null` still converts to `"null"`.
/// </summary>
public sealed class JsToTextCountTokensTests
{
    private const string Model = "count-fixture-model";

    [Test, Timeout(10_000)]
    public async Task ArrayTypeJoinsEveryElementLikeJavaScript(CancellationToken ct)
    {
        // `String(["", "a"])` is `",a"`, never `"a"`: the separator belongs to the element position.
        await AssertSameCountAsync(
            """{"type":["","a"],"description":"Value."}""",
            """{"type":",a","description":"Value."}""",
            ct);

        // `String([null, "foo"])` is `",foo"`: an array element that is null contributes an empty string.
        await AssertSameCountAsync(
            """{"type":[null,"foo"],"description":"Value."}""",
            """{"type":",foo","description":"Value."}""",
            ct);

        // `String([null])` is `""`, the same text as `String([""])`.
        await AssertSameCountAsync(
            """{"type":[null],"description":"Value."}""",
            """{"type":[""],"description":"Value."}""",
            ct);

        // Nested arrays recurse: `String([[], ["a"]])` is `",a"` and `String([["a"], []])` is `"a,"`.
        await AssertSameCountAsync(
            """{"type":[[],["a"]],"description":"Value."}""",
            """{"type":",a","description":"Value."}""",
            ct);
        await AssertSameCountAsync(
            """{"type":[["a"],[]],"description":"Value."}""",
            """{"type":"a,","description":"Value."}""",
            ct);

        // `String([[null]])` is `""`, the same text as `String([""])`.
        await AssertSameCountAsync(
            """{"type":[[null]],"description":"Value."}""",
            """{"type":[""],"description":"Value."}""",
            ct);
    }

    [Test, Timeout(10_000)]
    public async Task ArrayValuedEnumItemsFollowJavaScriptStringSemantics(CancellationToken ct)
    {
        // Array enum item `["", "foo"]` stringifies to `",foo"`, never `"foo"`.
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[["","foo"]]}""",
            """{"type":"string","description":"Pick.","enum":[",foo"]}""",
            ct);

        // Array enum item `[null, "foo"]` stringifies to `",foo"`, never `"null,foo"`.
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[[null,"foo"]]}""",
            """{"type":"string","description":"Pick.","enum":[",foo"]}""",
            ct);

        // Nested array enum items: `[[], ["hello world"]]` is `",hello world"`, `[[null]]` is `""` and
        // `[["a"], []]` is `"a,"`.
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[[[],["hello world"]]]}""",
            """{"type":"string","description":"Pick.","enum":[",hello world"]}""",
            ct);
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[[[null]]]}""",
            """{"type":"string","description":"Pick.","enum":[""]}""",
            ct);
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[[["a"],[]]]}""",
            """{"type":"string","description":"Pick.","enum":["a,"]}""",
            ct);
    }

    [Test, Timeout(10_000)]
    public async Task TopLevelNullEnumItemStillConvertsToNull(CancellationToken ct)
    {
        await AssertSameCountAsync(
            """{"type":"string","description":"Pick.","enum":[null]}""",
            """{"type":"string","description":"Pick.","enum":["null"]}""",
            ct);
        await AssertDifferentCountAsync(
            """{"type":"string","description":"Pick.","enum":[null]}""",
            """{"type":"string","description":"Pick.","enum":[""]}""",
            ct);

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertSameCountAsync(string probeProperty, string controlProperty, CancellationToken ct)
    {
        long probe = CountProperty(probeProperty);
        long control = CountProperty(controlProperty);
        await Assert.That(probe).IsEqualTo(control)
            .Because($"{probeProperty} must count like {controlProperty}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertDifferentCountAsync(string probeProperty, string controlProperty, CancellationToken ct)
    {
        long probe = CountProperty(probeProperty);
        long control = CountProperty(controlProperty);
        await Assert.That(probe).IsNotEqualTo(control)
            .Because($"{probeProperty} must not count like {controlProperty}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    /// <summary>Counts one Chat body whose single function tool carries the given property schema.</summary>
    private static long CountProperty(string propertyJson)
    {
        string body = $$"""
            {
              "model": "{{Model}}",
              "messages": [{ "role": "user", "content": "hello" }],
              "tools": [
                {
                  "type": "function",
                  "function": {
                    "name": "probe",
                    "description": "Probe.",
                    "parameters": {
                      "type": "object",
                      "properties": { "value": {{propertyJson}} }
                    }
                  }
                }
              ]
            }
            """;
        return TokenCounter.Count(new TokenCountParameters(Encoding.UTF8.GetBytes(body), Model)).TotalTokens;
    }
}
