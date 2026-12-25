using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// The vocabulary matrix must cover the whole closed vocabulary: 9 depths x 4 shapes x every member of
/// the four enums. The factors are literals, so dropping a depth or a shape from a data source turns
/// this red even though the matrix itself stays self-consistent.
/// </summary>
public sealed class RewriteVocabularyMatrixCoverageTests
{
    private const int DepthCount = 9;

    private const int ShapeCount = 4;

    [Test, Timeout(10_000)]
    public async Task GeneratedCasesMatchTheLiteralVocabularyFactors(CancellationToken ct)
    {
        int members = Enum.GetValues<JsonRewriteOpKind>().Length
            + Enum.GetValues<JsonPatchPredicate>().Length
            + Enum.GetValues<JsonSubtreeProducer>().Length
            + Enum.GetValues<JsonStringTransform>().Length;
        int depths = RewriteVocabularyMatrixTests.Depths().Count();
        int shapes = RewriteVocabularyMatrixTests.ShapeNames().Count();
        int cases = RewriteVocabularyMatrixTests.Cases().Count();

        await Assert.That(members).IsEqualTo(39);
        await Assert.That(depths).IsEqualTo(DepthCount);
        await Assert.That(shapes).IsEqualTo(ShapeCount);
        await Assert.That(cases).IsEqualTo(DepthCount * ShapeCount * members);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
