using System.Text;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

/// <summary>
/// The differential between the fail-fast probe and the issue-collecting walk it guards: over the Messages request
/// fixtures and corpus, handwritten boundary bodies and single-node mutations of the handwritten ones, the probe accepts
/// exactly when the walk reports nothing, and the validator answers with the walk's error bytes.
/// The expected body comes from the walk in this build, so the error-byte check proves that the probe never
/// changes which body is sent; <see cref="MessagesValidationOutcomeTests"/> pins outcomes and facts to an earlier build.
/// </summary>
public sealed class AnthropicMessagesRequestValidatorProbeTests
{
    /// <summary>Slices of the body set; each stays inside the per-test timeout.</summary>
    private const int Shards = 8;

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
        IReadOnlyList<byte[]> bodies = MessagesValidationBodies.All;
        var mismatches = new List<string>();
        int cases = 0;
        int accepted = 0;
        int rejected = 0;
        for (int index = shard; index < bodies.Count; index += Shards)
        {
            byte[] body = bodies[index];
            using JsonProbeDocument document = JsonProbeDocument.Probe(body);
            if (!document.Success || !document.Root.IsObject)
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
                    ProxyError? expected = AnthropicMessagesRequestValidator.CollectError(body, accept, mode, param);
                    bool probe = AnthropicMessagesRequestValidator.IsValidRoot(document.Root, accept, mode);
                    ProxyError? actual = AnthropicMessagesRequestValidator
                        .ValidateSchema(body, "application/json", document, accept, mode).Error;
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
}
