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

    private static JsonDocument ReadMetadata(string name) =>
        FixtureJson.ReadDocument(Path.Combine(AnthropicToChatRequestTests.DirectoryPath, name + ".meta.json"));
}
