using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>The Messages -&gt; Responses response and stream fixtures and their SSE comparison.</summary>
internal static class MessagesToResponsesFixture
{
    internal static string DirectoryPath(params string[] parts) =>
        FixtureJson.FixtureDirectory(["MessagesToResponses", .. parts]);

    internal static IEnumerable<string> ResponseCases() => Names("response", "*.upstream.json");

    internal static IEnumerable<string> StreamCases() => Names("stream", "*.upstream.sse");

    private static IEnumerable<string> Names(string directory, string pattern)
    {
        foreach (string path in Directory
            .EnumerateFiles(DirectoryPath(directory), pattern)
            .Order(StringComparer.Ordinal))
        {
            string file = Path.GetFileName(path);
            yield return file[..file.IndexOf('.')];
        }
    }

    internal static async Task<List<(string Event, string Data)>> ReadEventsAsync(string path, CancellationToken ct)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, ct);
        return Events(bytes);
    }

    internal static List<(string Event, string Data)> Events(ReadOnlyMemory<byte> sse)
    {
        var events = new List<(string Event, string Data)>();
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(sse));
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            events.Add((frame.Event ?? string.Empty, Canonical(frame.Data.Span)));
        }

        return events;
    }

    internal static string Canonical(ReadOnlySpan<byte> data) =>
        Encoding.UTF8.GetString(JsJsonWriter.Canonicalize(data));

    internal static string Describe(List<(string Event, string Data)> events) =>
        string.Join("\n", events.Select(static item => $"{item.Event} {item.Data}"));

    internal static void AssertSameEvents(
        string caseName,
        List<(string Event, string Data)> expected,
        List<(string Event, string Data)> actual)
    {
        string expectedText = Describe(expected);
        string actualText = Describe(actual);
        if (string.Equals(expectedText, actualText, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidDataException($"{caseName}: actual\n{actualText}\nexpected\n{expectedText}");
    }

    internal static void AssertDeltasRegistered(string caseName, JsonElement meta)
    {
        if (!meta.TryGetProperty("deltas", out JsonElement deltas))
        {
            return;
        }

        foreach (JsonElement delta in deltas.EnumerateArray())
        {
            FixtureJson.RequireTranslationDeltaId(caseName, delta);
        }
    }
}
