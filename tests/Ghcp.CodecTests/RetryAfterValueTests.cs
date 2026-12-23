using System.Text.Json;
using Ghcp.Features.UpstreamRecovery;

namespace Ghcp.CodecTests;

public sealed class RetryAfterValueTests
{
    public static IEnumerable<int> ParseRows() => UpstreamRecoveryPolicyTests.Rows("parsing");

    public static IEnumerable<int> FormatRows() => UpstreamRecoveryPolicyTests.Rows("formatting");

    [Test, MethodDataSource(nameof(ParseRows)), Timeout(10_000)]
    public async Task ParsesReferenceHeader(int index, CancellationToken ct)
    {
        using JsonDocument document = UpstreamRecoveryPolicyTests.ReadOracle();
        JsonElement row = document.RootElement.GetProperty("parsing")[index];
        string? value = row.GetProperty("value").GetString();
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(FixtureJson.FixtureDirectory("UpstreamRecovery"), "meta.json"));
        long reference = RetryAfterValue.ParseUpstreamDate(row.GetProperty("date").GetString())
            ?? meta.RootElement.GetProperty("start").GetInt64();
        bool parsed = RetryAfterValue.TryParse(value, reference, out long ms);
        JsonElement expected = row.GetProperty("ms");

        ct.ThrowIfCancellationRequested();
        await Assert.That(parsed ? ms : (long?)null).IsEqualTo(expected.ValueKind == JsonValueKind.Null ? null : expected.GetInt64());
    }

    [Test, MethodDataSource(nameof(FormatRows)), Timeout(10_000)]
    public async Task FormatsReferenceDelay(int index, CancellationToken ct)
    {
        using JsonDocument document = UpstreamRecoveryPolicyTests.ReadOracle();
        JsonElement row = document.RootElement.GetProperty("formatting")[index];
        ct.ThrowIfCancellationRequested();
        await Assert.That(RetryAfterValue.Format(row.GetProperty("ms").GetInt64())).IsEqualTo(row.GetProperty("text").GetString());
    }

    [Test, Arguments("١"), Arguments("０"), Arguments("7\u00a0"), Timeout(10_000)]
    public async Task DoesNotAcceptNonAsciiHeaderGrammar(string header, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(RetryAfterValue.TryParse(header, null, default, out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LargeFiniteDelayRemainsAValidServerMinimum(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool parsed = RetryAfterValue.TryParse("9223372036854776", null, default, out long ms);
        await Assert.That(parsed).IsTrue();
        await Assert.That(ms).IsEqualTo(long.MaxValue);
        await Assert.That(RetryAfterValue.Format(ms)).IsEqualTo("9223372036854776");
    }
}
