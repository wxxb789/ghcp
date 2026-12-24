using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.WireSelection;

namespace Ghcp.CodecTests;

public sealed class FidelityListsTests
{
    [Test, Timeout(10_000)]
    public async Task EveryKnownFieldHasExactlyOneDisposition(CancellationToken ct)
    {
        var mapped = AnthropicMessagesRequestDecoder.MappedFields;
        var semantic = SemanticFieldList.Fields.Keys;
        var ignored = IgnoredFieldList.Fields.Keys;
        var classified = mapped.Concat(semantic).Concat(ignored).ToArray();
        await Assert.That(classified.ToHashSet().SetEquals(AnthropicMessagesRequestDecoder.KnownFields)).IsTrue();
        await Assert.That(classified.Length).IsEqualTo(classified.Distinct().Count());
    }

    [Test]
    [Arguments("format-before-tier", "unsupported_output_config_format")]
    [Arguments("service-tier", "unsupported_service_tier")]
    [Arguments("built-in", "unsupported_server_tool")]
    [Arguments("tool-addition-definition", "unsupported_tool_addition_definition")]
    [Timeout(10_000)]
    public async Task SemanticFieldIsRejectedBeforeEncoding(string name, string code, CancellationToken ct)
    {
        using JsonDocument metadata = ReadMetadata(name);
        var (encoded, error) = await AnthropicToChatRequestTests.ReplayAsync(name, metadata.RootElement, ct);
        await Assert.That(encoded is null).IsTrue();
        await Assert.That(error?.HttpStatus).IsEqualTo(400);
        await Assert.That(error?.Code).IsEqualTo(code);
    }

    [Test]
    [Arguments("cache-and-citations", "lossy_field_ignored:messages[*].content[*].citations")]
    [Arguments("cache-and-citations", "lossy_field_ignored:system[*].cache_control")]
    [Arguments("unknown-fields", "lossy_field_ignored:context_management")]
    [Arguments("metadata-user-and-ignored", "lossy_field_ignored:metadata.ignored")]
    [Arguments("tool-choice-tool", "lossy_field_ignored:tool_choice.disable_parallel_tool_use")]
    [Arguments("tool-result-is-error", "lossy_tool_result_error_flag_dropped")]
    [Arguments("assistant-thinking-history", "lossy_thinking_omitted_from_prompt")]
    [Timeout(10_000)]
    public async Task EachIgnoredOccurrenceIsCounted(string name, string effect, CancellationToken ct)
    {
        using JsonDocument metadata = ReadMetadata(name);
        var (encoded, error) = await AnthropicToChatRequestTests.ReplayAsync(name, metadata.RootElement, ct);
        await Assert.That(error is null).IsTrue();
        int expected = metadata.RootElement.GetProperty("effects").GetProperty(effect).GetInt32();
        await Assert.That(encoded!.Effects.Count(actual => actual == effect)).IsEqualTo(expected).Because(effect);
    }

    /// <summary>
    /// Every key the recorded Claude Code corpus carries, with the disposition the field lists give it. A new key
    /// in a future capture fails this test until it is classified: the lists are checked against real traffic.
    /// References are ghc-proxy `src/adapters/anthropic-messages-adapter.ts` and the Chat patch list.
    /// </summary>
    private static readonly Dictionary<string, string> RecordedKeyDispositions = new(StringComparer.Ordinal)
    {
        // Top-level request members.
        ["model"] = "mapped",
        ["messages"] = "mapped",
        ["system"] = "mapped",
        ["tools"] = "mapped",
        ["max_tokens"] = "mapped:max_completion_tokens",
        ["temperature"] = "mapped",
        ["stream"] = "mapped",
        ["metadata"] = "ignored:lossy_field_ignored:metadata (only metadata.user_id is used)",
        ["thinking"] = "mapped:reasoning_effort/thinking_budget",
        ["context_management"] = "ignored:lossy_field_ignored:context_management",
        // Message content block members.
        ["type"] = "mapped",
        ["text"] = "mapped",
        ["id"] = "mapped",
        ["name"] = "mapped",
        ["input"] = "mapped",
        ["tool_use_id"] = "mapped",
        ["content"] = "mapped",
        ["is_error"] = "ignored:lossy_tool_result_error_flag_dropped",
        ["source"] = "mapped:image_url",
        ["cache_control"] = "ignored:lossy_field_ignored:*.cache_control",
        // Tool declaration members.
        ["description"] = "mapped",
        ["input_schema"] = "mapped:function.parameters",
        // metadata member.
        ["user_id"] = "mapped:user",
        // thinking members.
        ["adaptive"] = "mapped:lossy_adaptive_budget_synthesized",
        ["enabled"] = "mapped",
    };

    private static JsonDocument ReadMetadata(string name) =>
        FixtureJson.ReadDocument(Path.Combine(AnthropicToChatRequestTests.DirectoryPath, name + ".meta.json"));

    [Test, Timeout(20_000)]
    public async Task EveryRecordedKeyHasADisposition(CancellationToken ct)
    {
        await Task.CompletedTask;
        string directory = CorpusTests.ClaudeCodeDirectory;
        var observed = new SortedSet<string>(StringComparer.Ordinal);

        foreach (string file in Directory.GetFiles(directory, "*.json").Where(static path =>
                     !Path.GetFileName(path).Contains(".meta.", StringComparison.Ordinal)
                     && !Path.GetFileName(path).Contains(".oracle.", StringComparison.Ordinal)
                     && !Path.GetFileName(path).Contains(".out.", StringComparison.Ordinal)))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
            JsonElement body = document.RootElement;
            foreach (JsonProperty property in body.EnumerateObject())
            {
                observed.Add(property.Name);
            }

            foreach (JsonElement message in body.GetProperty("messages").EnumerateArray())
            {
                if (message.GetProperty("content").ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement block in message.GetProperty("content").EnumerateArray())
                {
                    foreach (JsonProperty property in block.EnumerateObject())
                    {
                        observed.Add(property.Name);
                    }
                }
            }

            if (body.TryGetProperty("tools", out JsonElement tools))
            {
                foreach (JsonElement tool in tools.EnumerateArray())
                {
                    foreach (JsonProperty property in tool.EnumerateObject())
                    {
                        observed.Add(property.Name);
                    }
                }
            }

            if (body.TryGetProperty("metadata", out JsonElement metadata))
            {
                foreach (JsonProperty property in metadata.EnumerateObject())
                {
                    observed.Add(property.Name);
                }
            }

            if (body.TryGetProperty("thinking", out JsonElement thinking) && thinking.ValueKind == JsonValueKind.Object)
            {
                observed.Add(thinking.GetProperty("type").GetString()!);
            }
        }

        string[] unknown = observed.Where(key => !RecordedKeyDispositions.ContainsKey(key)).ToArray();
        await Assert.That(unknown).IsEmpty().Because(string.Join(", ", unknown));
    }
}
