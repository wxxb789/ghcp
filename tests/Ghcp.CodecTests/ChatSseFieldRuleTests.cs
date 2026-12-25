using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.Conversation;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

/// <summary>
/// The eight pinned Chat field-rule edges: the passthrough frames every case with `fetch-event-stream`, and
/// the translated tier's Anthropic bytes come from ghc-proxy's `AnthropicStreamTranslator` over the same
/// chunks. Case 2 is the relocated 0007a pin (`StreamUsesSpecFieldRuleForChat`), now asserting the
/// documented rule rather than `Spec`.
/// </summary>
public sealed class ChatSseFieldRuleTests
{
    private static string Directory => Path.Combine(FixtureJson.FixtureDirectory("MessagesCountTokens"), "sse");

    public static IEnumerable<string> CaseIds()
    {
        foreach (string path in System.IO.Directory.GetFiles(Directory, "*.meta.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseIds)), Timeout(10_000)]
    public async Task CaseFramesAsTheFetchEventStreamOracle(string caseId, CancellationToken ct)
    {
        byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(Directory, caseId + ".upstream.sse"), ct);
        string expected = await File.ReadAllTextAsync(Path.Combine(Directory, caseId + ".oracle.sse"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(Directory, caseId + ".meta.json"));

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        await using var stream = new MemoryStream(upstream);
        bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(context.Response, stream, ct);
        string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

        await Assert.That(actual).IsEqualTo(expected).Because($"{caseId} passthrough");
        await Assert.That(unprojectable)
            .IsEqualTo(meta.RootElement.GetProperty("unprojectable").GetBoolean())
            .Because($"{caseId} unprojectable");

        if (meta.RootElement.GetProperty("translated").GetBoolean())
        {
            string translatedExpected = await File.ReadAllTextAsync(
                Path.Combine(Directory, caseId + ".translated.oracle.sse"),
                ct);
            // The encoder runs as events arrive: a decoder event borrows the frame buffer until the next frame.
            var buffer = new ArrayBufferWriter<byte>();
            using var encoder = new AnthropicMessagesStreamEncoder(buffer);
            await CopilotChatSseDecoder.DecodeAsync(
                _ => Task.FromResult<Stream>(new MemoryStream(upstream)),
                encoder.Write,
                _ => ValueTask.FromResult(new FlushResult()),
                ct);

            string translated = Encoding.UTF8.GetString(buffer.WrittenSpan);
            await Assert.That(translated).IsEqualTo(translatedExpected).Because($"{caseId} translated");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
