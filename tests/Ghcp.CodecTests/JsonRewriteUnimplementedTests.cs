using System.Text;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class JsonRewriteUnimplementedTests
{
    private static JsonRewriteNode Parse(string json) =>
        JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(json), rejectDuplicateKeys: false).Root!;

    [Test, Timeout(10_000)]
    public async Task UnimplementedPropertyPredicateThrows(CancellationToken ct)
    {
        JsonRewriteNode root = Parse("""{"x":1}""");
        JsonRewriteProperty property = root.Properties![0];
        NotSupportedException? caught = null;
        try
        {
            _ = JsonRewritePredicates.ShouldRemoveProperty(
                root,
                property,
                JsonPatchPredicate.MessagesCacheControlExtraKeys,
                "x",
                facts: null);
        }
        catch (NotSupportedException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnimplementedElementPredicateThrows(CancellationToken ct)
    {
        NotSupportedException? caught = null;
        try
        {
            _ = JsonRewritePredicates.ShouldRemoveElement(
                JsonRewriteNode.NewRaw("1"),
                JsonPatchPredicate.ResponsesBeforeLatestCompaction);
        }
        catch (NotSupportedException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnimplementedProducerThrows(CancellationToken ct)
    {
        NotSupportedException? caught = null;
        try
        {
            _ = JsonRewriteProducers.Produce(
                (JsonSubtreeProducer)99,
                Parse("{}"),
                parent: null,
                facts: null,
                concretePath: "tools");
        }
        catch (NotSupportedException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnimplementedStringTransformThrows(CancellationToken ct)
    {
        NotSupportedException? caught = null;
        try
        {
            _ = JsonRewriteProducers.RewriteString(
                JsonRewriteNode.NewString("value"),
                (JsonStringTransform)99);
        }
        catch (NotSupportedException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnimplementedStringTransformThrowsOnStreamingRewrite(CancellationToken ct)
    {
        NotSupportedException? caught = null;
        try
        {
            _ = JsonStreamRewriter.Rewrite(
                """{"system":"value"}"""u8.ToArray(),
                [JsonRewriteOp.RewriteString("system", (JsonStringTransform)99)]);
        }
        catch (NotSupportedException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FactsMarkedPredicateSetContainsOnlyResponsesMarkerString(CancellationToken ct)
    {
        foreach (JsonPatchPredicate predicate in Enum.GetValues<JsonPatchPredicate>())
        {
            await Assert.That(JsonRewritePredicates.IsFactsMarked(predicate))
                .IsEqualTo(predicate is JsonPatchPredicate.ResponsesMarkerString
                    or JsonPatchPredicate.ResponsesBeforeLatestCompaction)
                .Because(predicate.ToString());
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
