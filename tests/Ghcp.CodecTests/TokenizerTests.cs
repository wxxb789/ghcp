using System.Text.Json;
using Ghcp.Features.MessagesCountTokens;

namespace Ghcp.CodecTests;

/// <summary>
/// The two encodings against the `gpt-tokenizer@3.4.0` oracle: ids element for element, the catalog name
/// selection with its recorded delta, and the lazily loaded instance the counter uses.
/// </summary>
public sealed class TokenizerTests
{
    private static string Directory => Path.Combine(FixtureJson.FixtureDirectory("MessagesCountTokens"), "tokenizer");

    private static IReadOnlyList<(string Text, long[] Ids)> Read(string encoding)
    {
        using JsonDocument document = FixtureJson.ReadDocument(Path.Combine(Directory, encoding + ".oracle.json"));
        return [.. document.RootElement.EnumerateArray().Select(row => (
            row.GetProperty("text").GetString()!,
            row.GetProperty("ids").EnumerateArray().Select(static id => id.GetInt64()).ToArray()))];
    }

    private static async Task AssertIdsAsync(TokenizerEncoding encoding, string name, CancellationToken ct)
    {
        var backend = new TokenizerBackend(encoding);
        _ = backend.Count("load");
        foreach ((string text, long[] expected) in Read(name))
        {
            long[] actual = [.. backend.Backend!.EncodeToIds(text)];
            await Assert.That(actual.SequenceEqual(expected)).IsTrue()
                .Because($"{name} {text}: [{string.Join(",", actual)}] expected [{string.Join(",", expected)}]");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task O200kIdsMatchTheGptTokenizerOracle(CancellationToken ct) =>
        await AssertIdsAsync(TokenizerEncoding.O200kBase, "o200k_base", ct);

    [Test, Timeout(10_000)]
    public async Task Cl100kIdsMatchTheGptTokenizerOracle(CancellationToken ct) =>
        await AssertIdsAsync(TokenizerEncoding.Cl100kBase, "cl100k_base", ct);

    [Test, Timeout(10_000)]
    public async Task EncodingSelectionMapsTheCatalogName(CancellationToken ct)
    {
        (TokenizerEncoding o200k, bool o200kRecorded) = TokenCounter.SelectEncoding("o200k_base");
        (TokenizerEncoding cl100k, bool cl100kRecorded) = TokenCounter.SelectEncoding("cl100k_base");
        (TokenizerEncoding absent, bool absentRecorded) = TokenCounter.SelectEncoding(null);
        (TokenizerEncoding unknown, bool unknownRecorded) = TokenCounter.SelectEncoding("nope_base");
        await Assert.That(o200k).IsEqualTo(TokenizerEncoding.O200kBase);
        await Assert.That(o200kRecorded).IsFalse();
        await Assert.That(cl100k).IsEqualTo(TokenizerEncoding.Cl100kBase);
        await Assert.That(cl100kRecorded).IsFalse();
        await Assert.That(absent).IsEqualTo(TokenizerEncoding.O200kBase);
        await Assert.That(absentRecorded).IsFalse().Because("an absent encoding agrees with ghc-proxy and records no delta");
        await Assert.That(unknown).IsEqualTo(TokenizerEncoding.O200kBase);
        await Assert.That(unknownRecorded).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TheThreeLegacyEncodingsRecordTheTokenizerEffect(CancellationToken ct)
    {
        foreach (string legacy in new[] { "p50k_base", "p50k_edit", "r50k_base" })
        {
            var parameters = new TokenCountParameters(
                "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"hello\"}]}"u8.ToArray(),
                "grok-fixture")
            {
                RequestedEncoding = legacy,
            };
            TokenCountResult result = TokenCounter.Count(parameters);
            await Assert.That(result.Encoding).IsEqualTo(TokenizerEncoding.O200kBase).Because(legacy);
            await Assert.That(result.Effects).Contains("tokenizer").Because(legacy);
            await Assert.That(result.RequestedEncoding).IsEqualTo(TokenizerEncoding.O200kBase).Because(legacy);
        }

        var absent = new TokenCountParameters(
            "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"hello\"}]}"u8.ToArray(),
            "grok-fixture");
        TokenCountResult plain = TokenCounter.Count(absent);
        await Assert.That(plain.Effects).IsEmpty();
        await Assert.That(plain.RequestedEncoding).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConstructionLoadsNothingUntilTheFirstCount(CancellationToken ct)
    {
        var backend = new TokenizerBackend(TokenizerEncoding.Cl100kBase);
        await Assert.That(backend.LoadCount).IsEqualTo(0);
        await Assert.That(backend.Backend).IsNull();
        await Assert.That(backend.Count("hello")).IsEqualTo(1);
        await Assert.That(backend.LoadCount).IsEqualTo(1);
        await Assert.That(backend.Backend).IsNotNull();
        await Assert.That(backend.Count("hello")).IsEqualTo(1);
        await Assert.That(backend.LoadCount).IsEqualTo(1).Because("the second count reuses the loaded encoder");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonBmpAndBufferBoundaryStringsTokenizeAsTheOracle(CancellationToken ct)
    {
        foreach (string encoding in new[] { "o200k_base", "cl100k_base" })
        {
            TokenizerEncoding kind = encoding == "cl100k_base" ? TokenizerEncoding.Cl100kBase : TokenizerEncoding.O200kBase;
            var backend = new TokenizerBackend(kind);
            _ = backend.Count("load");
            var boundary = Read(encoding)
                .Where(static row => row.Text.Length >= 100 || row.Text.Any(char.IsSurrogate))
                .ToArray();
            await Assert.That(boundary.Length).IsGreaterThan(2).Because(encoding);
            foreach ((string text, long[] expected) in boundary)
            {
                long[] actual = [.. backend.Backend!.EncodeToIds(text)];
                await Assert.That(actual.SequenceEqual(expected)).IsTrue()
                    .Because($"{encoding} boundary text of {text.Length} chars: [{string.Join(",", actual)}] expected [{string.Join(",", expected)}]");
            }
        }

        var surrogate = new TokenizerBackend(TokenizerEncoding.O200kBase);
        await Assert.That(surrogate.Count("😀")).IsEqualTo(1);
        await Assert.That(new TokenizerBackend(TokenizerEncoding.Cl100kBase).Count("😀")).IsEqualTo(2);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomDeltaMatchesTheDeclaredDivergence(CancellationToken ct)
    {
        // `count-tokens-bom`: the pinned package loses a leading U+FEFF inside its rank lookup, so a token whose
        // bytes start with the BOM is unreachable there and it emits two byte tokens instead of one. The shipped
        // backend keeps the single token, so the fixture declares both sides: this asserts the declared ids, that
        // they still differ exactly where the delta says, and that a BOM after other bytes still agrees.
        using JsonDocument document = FixtureJson.ReadDocument(Path.Combine(Directory, "bom-delta.json"));
        int deltas = 0;
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            string encoding = row.GetProperty("encoding").GetString()!;
            string text = row.GetProperty("text").GetString()!;
            long[] reference = [.. row.GetProperty("reference").EnumerateArray().Select(static id => id.GetInt64())];
            long[] declared = [.. row.GetProperty("declared").EnumerateArray().Select(static id => id.GetInt64())];
            bool isDelta = row.GetProperty("delta").GetBoolean();
            var backend = new TokenizerBackend(
                encoding == "cl100k_base" ? TokenizerEncoding.Cl100kBase : TokenizerEncoding.O200kBase);
            _ = backend.Count("load");
            long[] actual = [.. backend.Backend!.EncodeToIds(text)];
            await Assert.That(actual.SequenceEqual(declared)).IsTrue()
                .Because($"{encoding} {text}: [{string.Join(",", actual)}] declared [{string.Join(",", declared)}]");
            bool differs = !actual.SequenceEqual(reference);
            await Assert.That(differs).IsEqualTo(isDelta)
                .Because($"{encoding} {text}: the recorded delta must still describe this backend and this package");
            deltas += differs ? 1 : 0;
        }

        await Assert.That(deltas).IsEqualTo(8).Because("a BOM that begins a piece diverges in both encodings, four texts each");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
