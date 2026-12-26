using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

/// <summary>One case per finite Responses result: the decoded conversation as an Anthropic message.</summary>
public sealed class MessagesToResponsesResponseTests
{
    public static IEnumerable<string> CaseNames() => MessagesToResponsesFixture.ResponseCases();

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task ResponseCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = MessagesToResponsesFixture.DirectoryPath("response");
        byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".upstream.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        MessagesToResponsesFixture.AssertDeltasRegistered(caseName, meta.RootElement);

        var effects = new List<string>();
        ConversationResponse decoded = CopilotResponsesResponseDecoder.Decode(upstream, effects);
        var output = new ArrayBufferWriter<byte>();
        AnthropicMessagesResponseEncoder.Write(output, decoded);
        string actual = System.Text.Encoding.UTF8.GetString(output.WrittenSpan);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".client.json"), ct);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected))
            .IsTrue()
            .Because($"{caseName}: actual {actual} expected {expected}");
        await Assert.That(effects.Count).IsEqualTo(0).Because(caseName);
    }
}
