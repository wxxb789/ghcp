using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.ImagesGenerations;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ImagesStreamTests
{
    private static async Task<JsonDocument> StreamFixtureAsync(CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(EmbeddingsImageEvidence.FilePath(
            EmbeddingsImageEvidence.GenerationsFixtures + "/stream.json"), ct));

    private static async Task<string> ExpectedAsync(string name, CancellationToken ct)
    {
        using JsonDocument document = await StreamFixtureAsync(ct);
        return document.RootElement.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name)
            .GetProperty("expected").GetString()!;
    }

    private static async Task<string> CopyAsync(string input, CancellationToken ct)
    {
        await using var source = new MemoryStream(Encoding.UTF8.GetBytes(input));
        await using var destination = new MemoryStream();
        PipeWriter output = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        try
        {
            await ImagesStreamWriter.PumpAsync(source, output, null, ct, ct);
        }
        finally
        {
            await output.CompleteAsync();
        }

        return Encoding.UTF8.GetString(destination.ToArray());
    }

    [Test]
    public async Task FramesPreserveIdEventDataInOrder(CancellationToken ct)
    {
        const string input = "id: 1\nevent: image\ndata: {\"a\":1}\n\nid: 2\nevent: image\ndata: {\"b\":2}\n\n";
        await Assert.That(await CopyAsync(input, ct))
            .IsEqualTo(await ExpectedAsync("frames-preserve-id-event-data-in-order", ct));
    }

    [Test]
    public async Task MultilineDataForwardedVerbatim(CancellationToken ct)
    {
        const string input = "data: line1\ndata: line2\n\n";
        await Assert.That(await CopyAsync(input, ct))
            .IsEqualTo(await ExpectedAsync("multiline-data-forwarded-verbatim", ct));
    }

    [Test]
    public async Task CommentsAndRetryDropped(CancellationToken ct)
    {
        const string input = ": comment\nretry: 1000\nevent: image\nid: kept\ndata: {\"ok\":true}\n\n: trailing\n\n";
        await Assert.That(await CopyAsync(input, ct))
            .IsEqualTo(await ExpectedAsync("comments-and-retry-dropped", ct));
    }

    [Test]
    public async Task DoneFrameForwardsWithoutData(CancellationToken ct)
    {
        const string input = "event: done\n\n";
        await Assert.That(await CopyAsync(input, ct))
            .IsEqualTo(await ExpectedAsync("done-frame-forwards-without-data", ct));
    }

    [Test]
    public async Task ErrorEnvelopeSerializedForTimeout(CancellationToken ct)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        ImagesStreamWriter.WriteErrorFrame(buffer, timeout: true);
        await Assert.That(Encoding.UTF8.GetString(buffer.WrittenSpan))
            .IsEqualTo(await ExpectedAsync("error-envelope-serialized-for-timeout", ct));
        var server = new System.Buffers.ArrayBufferWriter<byte>();
        ImagesStreamWriter.WriteErrorFrame(server, timeout: false);
        await Assert.That(Encoding.UTF8.GetString(server.WrittenSpan))
            .IsEqualTo(await ExpectedAsync("error-envelope-serialized-for-server-error", ct));
    }

    [Test]
    public async Task UpstreamErrorFrameForwarded(CancellationToken ct)
    {
        const string input = "event: error\ndata: {\"error\":{\"message\":\"upstream failed\",\"type\":\"server_error\"}}\n\n";
        await Assert.That(await CopyAsync(input, ct))
            .IsEqualTo(await ExpectedAsync("upstream-error-frame-forwarded", ct));
    }
}
