using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Facts-marked predicates on a <c>RemoveArrayElementsWhere</c> op: the scan's per-index marks decide,
/// with and without marks, and both executors return the same bytes. Without the facts fallback the
/// DOM arm threw where the streaming arm kept every element.
/// </summary>
public sealed class RewriteVocabularyMatrixFactsTests
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1024 };

    public static IEnumerable<JsonPatchPredicate> FactsMarkedPredicates()
    {
        foreach (JsonPatchPredicate predicate in Enum.GetValues<JsonPatchPredicate>())
        {
            if (JsonRewritePredicates.IsFactsMarked(predicate))
            {
                yield return predicate;
            }
        }
    }

    [Test, MethodDataSource(nameof(FactsMarkedPredicates)), Timeout(10_000)]
    public async Task UnmarkedFactsKeepEveryElement(JsonPatchPredicate predicate, CancellationToken ct)
    {
        const string document = """{"input":[{"a":1},{"a":2}]}""";

        await AssertAgreement(predicate, null, document, document, expectedChange: false, ct);

        var elsewhere = new RequestFacts();
        elsewhere.MarkArrayElementRemoved("other", predicate, 1);
        await AssertAgreement(predicate, elsewhere, document, document, expectedChange: false, ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(FactsMarkedPredicates)), Timeout(10_000)]
    public async Task MarkedFactsRemoveTheRecordedIndices(JsonPatchPredicate predicate, CancellationToken ct)
    {
        const string document = """{"input":[{"a":1},{"a":2}]}""";
        const string expected = """{"input":[{"a":1}]}""";

        var facts = new RequestFacts();
        facts.MarkArrayElementRemoved("input", predicate, 1);
        await AssertAgreement(predicate, facts, document, expected, expectedChange: true, ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertAgreement(
        JsonPatchPredicate predicate,
        RequestFacts? facts,
        string document,
        string expected,
        bool expectedChange,
        CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(document);
        JsonRewriteOp[] ops = [JsonRewriteOp.RemoveArrayElementsWhere("input", predicate)];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["x-r"] = "1" };
        string label = $"{predicate} facts={(facts is null ? "null" : "set")}";

        JsonRewriteResult? stream = null;
        bool streamThrew = false;
        try
        {
            stream = JsonStreamRewriter.Rewrite(bytes, ops, facts, headers);
        }
        catch (NotSupportedException)
        {
            streamThrew = true;
        }

        JsonRewriteResult? dom = null;
        bool domThrew = false;
        try
        {
            JsonRewriteNode root = JsonRewriteParser.Parse(bytes, rejectDuplicateKeys: false).Root!;
            dom = JsonStreamRewriter.RewriteDocument(root, bytes, hadBom: false, ops, facts, headers);
        }
        catch (NotSupportedException)
        {
            domThrew = true;
        }

        await Assert.That(streamThrew).IsFalse().Because($"stream threw for {label}");
        await Assert.That(domThrew).IsFalse().Because($"dom threw for {label}");

        using JsonDocument streamBody = JsonDocument.Parse(stream!.Body, DocumentOptions);
        using JsonDocument domBody = JsonDocument.Parse(dom!.Body, DocumentOptions);
        using JsonDocument expectedBody = JsonDocument.Parse(expected, DocumentOptions);
        await Assert.That(FixtureJson.CanonicalEqual(streamBody.RootElement, expectedBody.RootElement))
            .IsTrue()
            .Because($"{label}: stream {Encoding.UTF8.GetString(stream.Body.Span)}");
        await Assert.That(FixtureJson.CanonicalEqual(domBody.RootElement, expectedBody.RootElement))
            .IsTrue()
            .Because($"{label}: dom {Encoding.UTF8.GetString(dom.Body.Span)}");
        await Assert.That(FixtureJson.CanonicalEqual(streamBody.RootElement, domBody.RootElement))
            .IsTrue()
            .Because($"{label}: stream and dom disagree");
        await Assert.That(stream.BodyChanged).IsEqualTo(expectedChange).Because($"{label}: stream change");
        await Assert.That(dom.BodyChanged).IsEqualTo(expectedChange).Because($"{label}: dom change");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
