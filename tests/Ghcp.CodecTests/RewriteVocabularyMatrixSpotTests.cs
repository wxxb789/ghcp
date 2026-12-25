namespace Ghcp.CodecTests;

/// <summary>
/// The vocabulary-matrix cases the executor mutations turn red, in their own small class so each
/// mutation's TRX stays a scoped log: the deepest object frame (path capacity), the streaming array
/// arm's placeholder decision and the unified DOM array predicate.
/// </summary>
public sealed class RewriteVocabularyMatrixSpotTests
{
    public static IEnumerable<(int Depth, string Shape, string Member)> Cases()
    {
        yield return (63, "objects", "JsonPatchPredicate.Null");
        yield return (32, "alternating-array-first", "JsonPatchPredicate.MessagesPlaceholderThinking");
        yield return (33, "objects", "JsonPatchPredicate.ChatDeltaRoleDropped");
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task Spot(int depth, string shape, string member, CancellationToken ct) =>
        await VocabularyMatrixRunner.Run(depth, shape, member, ct);
}
