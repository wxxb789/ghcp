using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>Goal 0025 N1: the raw-byte prefix and marker probes against the decoded-string reference.</summary>
public sealed class EscapedPromptProbeTests
{
    private const string Prefix = AnthropicMessagesRequestFacts.CompactSystemPromptPrefix;

    private const string MarkerJson =
        """__SUBAGENT_MARKER__{\"session_id\":\"s\",\"agent_id\":\"a\",\"agent_type\":\"t\"}""";

    /// <summary>Raw JSON string contents (between the quotes) that the differential combines.</summary>
    private static readonly string[] Fragments =
    [
        "", "a", " ", "é", "😀", "\\n", "\\r\\n", "\\t", "\\b", "\\f", "\\\"", "\\\\", "\\/",
        "\\\\u005f", "\\\\users", "\\u005f", "\\u005F", "\\u0053", "\\u0020", "\\u000a", "\\u00a0",
        "\\u2028", "\\ufeff", "\\ud800", "\\udc00", "\\ud83d\\ude00", "\\u2019", "_", "__SUBAGENT",
        "_MARKER__", "\\u005f_SUBAGENT_MARKER__", "__SUBAGENT_MARKER__", "__SUBAGENT_\\u004dARKER__",
        "{\\\"session_id\\\":\\\"s\\\"}", "<system-reminder>", "</system-reminder>", Prefix,
        "You are a helpful AI assistant", " tasked with summarizing conversations",
        "\\u0059ou are a helpful AI assistant tasked with summarizing conversation\\u0073",
        "You\\u0020are a helpful AI assistant tasked with summarizing conversations",
    ];

    [Test, Timeout(10_000)]
    public async Task ProbesAgreeWithTheDecodedString(CancellationToken ct)
    {
        var random = new Random(25);
        var cases = new List<string>(Fragments);
        cases.AddRange(Fragments.SelectMany(first => Fragments.Select(second => first + second)));
        for (int index = 0; index < 20_000; index++)
        {
            cases.Add(string.Concat(Enumerable.Range(0, random.Next(1, 7))
                .Select(_ => Fragments[random.Next(Fragments.Length)])));
        }

        var disagreements = new List<string>();
        int starts = 0;
        int markers = 0;
        int clear = 0;
        foreach (string content in cases)
        {
            ct.ThrowIfCancellationRequested();
            byte[] raw = Encoding.UTF8.GetBytes(content);
            string decoded = Decode(content);
            bool startsWith = decoded.StartsWith(Prefix, StringComparison.Ordinal);
            bool hasMarker = decoded.Contains(SubagentMarkerText.Prefix, StringComparison.Ordinal);
            bool mayContain = JsonStringProbe.MayContainMarker(raw);
            if (JsonStringProbe.StartsWith(raw, Encoding.UTF8.GetBytes(Prefix)) != startsWith
                || (hasMarker && !mayContain))
            {
                disagreements.Add(content);
            }

            starts += startsWith ? 1 : 0;
            markers += hasMarker ? 1 : 0;
            clear += mayContain ? 0 : 1;
        }

        await Assert.That(disagreements).IsEmpty();
        await Assert.That(starts).IsGreaterThan(0);
        await Assert.That(markers).IsGreaterThan(0);
        await Assert.That(clear).IsGreaterThan(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("C:\\\\users\\\\dev")]
    [Arguments("don\\u2019t\\u000a")]
    [Arguments("line\\n\\\"quoted\\\" é")]
    public async Task EscapesThatCannotSpellTheMarkerKeepTheStringUndecoded(string content, CancellationToken ct)
    {
        await Assert.That(JsonStringProbe.MayContainMarker(Encoding.UTF8.GetBytes(content))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FactsAndDecodedInstructionsMatchTheStringReference(CancellationToken ct)
    {
        var random = new Random(26);
        var cases = new List<string>(Fragments)
        {
            MarkerJson,
            "before\\n<system-reminder>\\n" + MarkerJson + "\\n</system-reminder>\\u00a0after",
            "\\u005f" + MarkerJson[1..],
            "\\n\\n" + MarkerJson + "\\u2028",
        };
        for (int index = 0; index < 500; index++)
        {
            cases.Add(string.Concat(Enumerable.Range(0, random.Next(1, 5))
                .Select(_ => Fragments[random.Next(Fragments.Length)]))
                + (index % 5 == 0 ? MarkerJson : string.Empty));
        }

        foreach (string content in cases)
        {
            ct.ThrowIfCancellationRequested();
            string stripped = SubagentMarkerText.Strip(Decode(content), out SubagentMarkerPayload? marker);
            byte[] body = Request(content);
            using RequestBufferLease lease = await LeaseAsync(body, ct);
            AnthropicMessagesRequestFacts facts =
                AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts!;

            await Assert.That(facts.CompactSystemPromptStart)
                .IsEqualTo(Decode(content).StartsWith(Prefix, StringComparison.Ordinal)).Because(content);
            await Assert.That(facts.HasMarker).IsEqualTo(marker is not null).Because(content);
            // The block carries an extra cache_control key, counted only when the strip keeps it.
            await Assert.That(facts.CacheControlSanitizedCount).IsEqualTo(stripped.Length > 0 ? 1 : 0).Because(content);

            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                lease, facts, facts.Model, new CopilotRequestContext());
            await Assert.That(request.Instructions is [ConversationPart.TextPart part] ? part.Text.Decode() : string.Empty).IsEqualTo(stripped).Because(content);
        }
    }

    private static byte[] Request(string content) => EscapedPromptRequest.Create(content);

    private static string Decode(string content)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes("\"" + content + "\""));
        reader.Read();
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // Unpaired surrogate escapes: the parsed node decodes them as JavaScript does.
            byte[] token = Encoding.UTF8.GetBytes("\"" + content + "\"");
            JsonRewriteNode.FromEncoded(token).TryGetString(out string? text);
            return text!;
        }
    }

    private static Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct) =>
        EscapedPromptRequest.LeaseAsync(body, ct);
}
