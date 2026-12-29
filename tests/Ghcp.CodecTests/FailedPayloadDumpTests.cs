using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.FailedPayloadDump;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using DispatchFixture = Ghcp.CodecTests.UpstreamDispatcherBoundaryTests.DispatchFixture;
using TestBearer = Ghcp.CodecTests.UpstreamDispatcherBoundaryTests.TestBearer;

namespace Ghcp.CodecTests;

public sealed class FailedPayloadDumpTests
{
    private const string DefaultError = "Failed to create responses";
    private const string ResponseHeaderMarker = "dummy-response-header-value";
    private static readonly DateTimeOffset Instant = new(2026, 12, 28, 12, 34, 56, 789, TimeSpan.Zero);
    private static readonly string[] DumpFields = ["timestamp", "error", "payload"];
    private static readonly string[] OrderedPayloadFields = ["z", "m", "a"];

    [Test, Timeout(10_000)]
    public async Task DumpWritesOnlyOnStatusCode400(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        foreach (int status in new[] { 200, 399, 401, 403, 404, 413, 429, 500 })
        {
            UpstreamFailedPayload failure = Payload(status: status);
            await Assert.That(FailedPayloadDumpWriter.Build(failure, Instant)).IsNull().Because($"HTTP {status}");
            await fixture.Dump.DumpAsync(failure, ct);
        }

        await fixture.Dump.DumpAsync(Payload(), ct);

        await Assert.That(fixture.Store.Writes.Single()).IsEqualTo(fixture.DumpPath);
    }

    [Test, Timeout(10_000)]
    public async Task InvalidOrAbsentRequestJsonIsNotDumped(CancellationToken ct)
    {
        using JsonDocument cases = await ReadFixtureAsync("shape-cases.json", ct);
        foreach (JsonElement input in cases.RootElement.GetProperty("invalid").EnumerateArray())
        {
            byte[]? bytes = FailedPayloadDumpWriter.Build(Payload(body: input.GetString()!), Instant);
            await Assert.That(bytes).IsNull().Because(input.GetRawText());
        }
    }

    [Test, Timeout(10_000)]
    public async Task DumpFileShapeMatchesReference(CancellationToken ct)
    {
        using JsonDocument cases = await ReadFixtureAsync("shape-cases.json", ct);
        string body = cases.RootElement.GetProperty("valid").GetString()!;
        byte[] expected = await File.ReadAllBytesAsync(FixturePath("dump-oracle.json"), ct);

        byte[] actual = FailedPayloadDumpWriter.Build(Payload(body: body, message: "bad payload"), Instant)!;

        await Assert.That(actual.SequenceEqual(expected)).IsTrue().Because("the reference layout includes UTF-8, LF and the final newline");
        using JsonDocument dump = JsonDocument.Parse(actual);
        using JsonDocument upstream = JsonDocument.Parse(body);
        JsonElement root = dump.RootElement;
        await Assert.That(root.EnumerateObject().Select(static property => property.Name).SequenceEqual(DumpFields)).IsTrue();
        await Assert.That(root.GetProperty("error").GetProperty("status").GetInt32()).IsEqualTo(400);
        await Assert.That(JsonElement.DeepEquals(root.GetProperty("payload"), upstream.RootElement)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task TimestampUsesUtcAndFileNameEscapesOnlyTimestampSeparators(CancellationToken ct)
    {
        using JsonDocument cases = await ReadFixtureAsync("shape-cases.json", ct);
        DateTimeOffset local = Instant.ToOffset(TimeSpan.FromHours(5.5));

        await Assert.That(FailedPayloadDumpWriter.Timestamp(local)).IsEqualTo("2026-12-28T12:34:56.789Z");
        await Assert.That(FailedPayloadDumpWriter.FileName(local))
            .IsEqualTo(cases.RootElement.GetProperty("filename").GetString());
    }

    [Test, Timeout(10_000)]
    public async Task PruneKeepsNewestTwentyLexicographic(CancellationToken ct)
    {
        using JsonDocument cases = await ReadFixtureAsync("prune-cases.json", ct);
        string[] names = Strings(cases.RootElement.GetProperty("names"));
        string[] expected = Strings(cases.RootElement.GetProperty("survivors"));

        IReadOnlyList<string> expired = FailedPayloadDumpWriter.Expired(names);
        string[] survivors = names.Except(expired, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        await Assert.That(expired.Count).IsEqualTo(5);
        await Assert.That(survivors.SequenceEqual(expected)).IsTrue();
        await Assert.That(expired.SequenceEqual(expired.Order(StringComparer.Ordinal))).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task PruneIgnoresNonmatchingNames(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] names = [.. PriorDumps(20), "001.json", "001-not-json.txt", "000-note.JSON", "0000-too-many.json", "٠٠١-unicode.json"];

        await Assert.That(FailedPayloadDumpWriter.Expired(names)).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task PruneStartsOnTheTwentyFirstFile(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        Directory.CreateDirectory(fixture.DumpDirectory);
        string[] oldNames = PriorDumps(19).ToArray();
        foreach (string name in oldNames)
        {
            await File.WriteAllTextAsync(Path.Combine(fixture.DumpDirectory, name), "{}", ct);
        }

        await fixture.Dump.DumpAsync(Payload(), ct);
        string firstWrite = fixture.DumpPath;
        await Assert.That(Directory.GetFiles(fixture.DumpDirectory).Length).IsEqualTo(20);
        await Assert.That(fixture.Store.Deletes).IsEmpty();

        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Dump.DumpAsync(Payload(), ct);

        await Assert.That(fixture.Store.Deletes.Single()).IsEqualTo(Path.Combine(fixture.DumpDirectory, oldNames[0]));
        await Assert.That(Directory.GetFiles(fixture.DumpDirectory).Length).IsEqualTo(20);
        await Assert.That(File.Exists(firstWrite) && File.Exists(fixture.DumpPath)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SameTimestampOverwritesThePriorPayload(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        await fixture.Dump.DumpAsync(Payload(body: "[1]"), ct);
        await fixture.Dump.DumpAsync(Payload(body: "[2]"), ct);

        await Assert.That(Directory.EnumerateFiles(fixture.DumpDirectory).Single()).IsEqualTo(fixture.DumpPath);
        using JsonDocument dump = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture.DumpPath, ct));
        await Assert.That(dump.RootElement.GetProperty("payload")[0].GetInt32()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task PayloadPreservesStringWhitespaceUnicodeNumbersAndPropertyOrder(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        const string body = """ { "z" : "  café 雪\t\n ", "m" : 1.2300e+04, "a" : 9007199254740993 } """;
        using JsonDocument dump = JsonDocument.Parse(FailedPayloadDumpWriter.Build(Payload(body: body), Instant)!);
        JsonElement payload = dump.RootElement.GetProperty("payload");

        await Assert.That(payload.EnumerateObject().Select(static property => property.Name).SequenceEqual(OrderedPayloadFields))
            .IsTrue();
        await Assert.That(payload.GetProperty("z").GetString()).IsEqualTo("  café 雪\t\n ");
        await Assert.That(payload.GetProperty("m").GetRawText()).IsEqualTo("1.2300e+04");
        await Assert.That(payload.GetProperty("a").GetInt64()).IsEqualTo(9007199254740993L);
    }

    [Test, Timeout(10_000)]
    public async Task UsesUpstreamStringMessageOrResponsesFallback(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        foreach ((string response, string expected) in new[]
        {
            ("""{"error":{"message":"rejected by upstream"}}""", "rejected by upstream"),
            ("""{"error":{"message":400}}""", DefaultError),
            ("""{"message":"not the nested error message"}""", DefaultError),
            ("not JSON", DefaultError),
        })
        {
            await DispatchBadRequestAsync(fixture, response, fixture.Dump.DumpAsync, ct);
            using JsonDocument dump = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture.DumpPath, ct));
            await Assert.That(dump.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo(expected).Because(response);
        }
    }

    [Test, Timeout(10_000)]
    public async Task DumpNeverContainsBearerOrRequestAndResponseHeaders(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        using JsonDocument cases = await ReadFixtureAsync("shape-cases.json", ct);
        await DispatchBadRequestAsync(fixture, """{"error":{"message":"bad"}}""", fixture.Dump.DumpAsync, ct);

        string text = await File.ReadAllTextAsync(fixture.DumpPath, ct);
        foreach (string excluded in Strings(cases.RootElement.GetProperty("excludedFields"))
            .Concat([new TestBearer().CurrentToken, "dummy-request-header-value", ResponseHeaderMarker]))
        {
            await Assert.That(text.Contains(excluded, StringComparison.OrdinalIgnoreCase)).IsFalse().Because(excluded);
        }
    }

    [Test, Timeout(10_000)]
    public async Task StoreIOExceptionDoesNotReplaceTheUpstreamFailure(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        fixture.Store.FailWrite = true;

        await DispatchBadRequestAsync(fixture, """{"error":{"message":"upstream"}}""", fixture.Dump.DumpAsync, ct);

        await Assert.That(fixture.Store.Writes.Single()).IsEqualTo(fixture.DumpPath);
        await Assert.That(Directory.GetFiles(fixture.DumpDirectory)).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task UsesOwnerOnlyDirectoryAndAtomicFileStoreWithInjectedTime(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(10));

        await fixture.Dump.DumpAsync(Payload(), ct);

        string path = Path.Combine(fixture.DumpDirectory, "400-2026-12-28T12-34-56-799Z.json");
        await Assert.That(fixture.Store.EnsuredDirectories.Single()).IsEqualTo(fixture.DumpDirectory);
        await Assert.That(fixture.Store.Writes.Single()).IsEqualTo(path);
        using JsonDocument dump = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        await Assert.That(dump.RootElement.GetProperty("timestamp").GetString()).IsEqualTo("2026-12-28T12:34:56.799Z");
    }

    [Test, Timeout(10_000)]
    public async Task TerminalHookRecordCarriesTheOriginalRequestMemory(CancellationToken ct)
    {
        using var fixture = new DumpFixture();
        byte[] body = """{"store":false,"input":"shaped"}"""u8.ToArray();
        var captured = new List<UpstreamFailedPayload>();
        await DispatchBadRequestAsync(fixture, """{"error":{"message":"bad"}}""", (payload, _) =>
        {
            captured.Add(payload);
            return ValueTask.CompletedTask;
        }, ct, body);

        await Assert.That(captured.Count).IsEqualTo(1);
        var expected = new UpstreamFailedPayload(400, body, "bad");
        await Assert.That(captured[0]).IsEqualTo(expected).Because("record equality on ReadOnlyMemory checks the original slice");
    }

    private static async Task DispatchBadRequestAsync(
        DumpFixture fixture, string responseBody, Func<UpstreamFailedPayload, CancellationToken, ValueTask> onFailed,
        CancellationToken ct, byte[]? requestBody = null)
    {
        using var dispatch = new DispatchFixture(fixture.Clock, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(responseBody) };
            response.Headers.TryAddWithoutValidation("x-dump-test-response", ResponseHeaderMarker);
            return Task.FromResult(response);
        });
        var attempt = new UpstreamAttempt(new TestBearer(), HttpMethod.Post, "/responses",
            requestBody ?? """{"model":"gpt-4.1","input":"hi"}"""u8.ToArray(),
            new Dictionary<string, string> { ["x-dump-test-request"] = "dummy-request-header-value" }, UpstreamRetryClass.None,
            DefaultError: DefaultError, OnFailedPayload: onFailed);

        UpstreamFailureException? failure = await Assert.ThrowsAsync<UpstreamFailureException>(
            async () => (await dispatch.Dispatcher.SendAsync(attempt, ct)).Dispose());
        await Assert.That(failure!.StatusCode).IsEqualTo(400);
    }

    private static UpstreamFailedPayload Payload(int status = 400, string body = "{}", string message = DefaultError) =>
        new(status, Encoding.UTF8.GetBytes(body), message);

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "FailedPayloadDump", name);

    private static async Task<JsonDocument> ReadFixtureAsync(string name, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(FixturePath(name), ct));

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(static item => item.GetString()!)];

    private static IEnumerable<string> PriorDumps(int count) => Enumerable.Range(0, count)
        .Select(index => FailedPayloadDumpWriter.FileName(Instant.AddDays(-1).AddMilliseconds(index)));

    private sealed class DumpFixture : IAppDataLocation, IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ghcp-dump-codec-");

        public DumpFixture() => Dump = new FailedPayloadDump(this, Store, Clock, true, NullLogger<FailedPayloadDump>.Instance);

        public RecordingFileStore Store { get; } = new();
        public FakeTimeProvider Clock { get; } = new(Instant);
        public FailedPayloadDump Dump { get; }
        public string DumpDirectory => Path.Combine(_directory.FullName, "dumps");
        public string DumpPath => Path.Combine(DumpDirectory, FailedPayloadDumpWriter.FileName(Clock.GetUtcNow()));

        public string GetAppDirectory() => _directory.FullName;
        public string GetGhcProxyDirectory() => throw new NotSupportedException();
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class RecordingFileStore : IOwnerOnlyFileStore
    {
        public List<string> EnsuredDirectories { get; } = [];
        public List<string> Writes { get; } = [];
        public List<string> Deletes { get; } = [];
        public bool FailWrite { get; set; }

        public void EnsureDirectory(string directoryPath)
        {
            EnsuredDirectories.Add(directoryPath);
            Directory.CreateDirectory(directoryPath);
        }

        public async Task WriteAtomicallyAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken ct)
        {
            Writes.Add(filePath);
            if (FailWrite)
            {
                throw new IOException("simulated write failure");
            }

            await using FileStream stream = File.Create(filePath);
            await writeContent(stream, ct);
        }

        public Task DeleteIfExistsAsync(string filePath, CancellationToken ct)
        {
            Deletes.Add(filePath);
            File.Delete(filePath);
            return Task.CompletedTask;
        }

        public Task<byte[]?> ReadAllBytesAsync(string filePath, Action<string>? onRepairWarning, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
