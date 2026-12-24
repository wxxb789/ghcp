using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Every member of the closed rewrite vocabulary at object-frame depth boundaries, in four container
/// shapes, executed by both the streaming rewriter and the DOM rewriter: canonically equal bodies, an
/// observable effect (or a throw on both sides), and the wrapper depth each case was built for.
/// </summary>
public sealed class RewriteVocabularyMatrixTests
{
    public static IEnumerable<int> Depths() => [15, 16, 17, 31, 32, 33, 63, 64, 65];

    public static IEnumerable<string> ShapeNames() =>
        ["objects", "arrays-of-arrays", "alternating-object-first", "alternating-array-first"];

    public static IEnumerable<string> MemberNames()
    {
        foreach (JsonRewriteOpKind kind in Enum.GetValues<JsonRewriteOpKind>())
        {
            yield return nameof(JsonRewriteOpKind) + "." + kind;
        }

        foreach (JsonPatchPredicate predicate in Enum.GetValues<JsonPatchPredicate>())
        {
            yield return nameof(JsonPatchPredicate) + "." + predicate;
        }

        foreach (JsonSubtreeProducer producer in Enum.GetValues<JsonSubtreeProducer>())
        {
            yield return nameof(JsonSubtreeProducer) + "." + producer;
        }

        foreach (JsonStringTransform transform in Enum.GetValues<JsonStringTransform>())
        {
            yield return nameof(JsonStringTransform) + "." + transform;
        }
    }

    public static IEnumerable<(int Depth, string Shape, string Member)> Cases()
    {
        foreach (int depth in Depths())
        {
            foreach (string shape in ShapeNames())
            {
                foreach (string member in MemberNames())
                {
                    yield return (depth, shape, member);
                }
            }
        }
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task Matrix(int depth, string shape, string member, CancellationToken ct) =>
        await VocabularyMatrixRunner.Run(depth, shape, member, ct);
}
