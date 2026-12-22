using System.Text.Json;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

internal static class AnthropicToChatUnionFixture
{
    public static bool EncodesStopReason(ConversationStopReason reason) => reason is
        ConversationStopReason.None or ConversationStopReason.Unmapped or ConversationStopReason.EndTurn
        or ConversationStopReason.MaxTokens or ConversationStopReason.StopSequence or ConversationStopReason.ToolUse
        or ConversationStopReason.ContentFilter or ConversationStopReason.Refusal or ConversationStopReason.PauseTurn;

    public static async Task AssertCoverageAsync(string union, IEnumerable<string> exercised)
    {
        using JsonDocument source = FixtureJson.ReadDocument(Path.Combine(
            FixtureJson.FixtureDirectory("AnthropicToChat"), "ir-union-members.json"));
        string?[] members = source.RootElement.GetProperty(union).EnumerateArray().Select(value => value.GetString())
            .Order(StringComparer.Ordinal).ToArray();
        await Assert.That(exercised.Order(StringComparer.Ordinal).SequenceEqual(members)).IsTrue().Because(union);
    }
}
