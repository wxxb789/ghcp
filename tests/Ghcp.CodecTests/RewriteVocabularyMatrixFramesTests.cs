namespace Ghcp.CodecTests;

/// <summary>
/// Each shape's wrapper reaches exactly the case depth, measured with
/// <c>Utf8JsonReader.CurrentDepth</c> over the serialized wrapper. Flattening a shape by one level or
/// dropping a depth from the depth source turns this red.
/// </summary>
public sealed class RewriteVocabularyMatrixFramesTests
{
    public static IEnumerable<(string Shape, int Depth)> Cases()
    {
        foreach (string shape in RewriteVocabularyMatrixTests.ShapeNames())
        {
            foreach (int depth in RewriteVocabularyMatrixTests.Depths())
            {
                yield return (shape, depth);
            }
        }
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task WrapperReachesTheCaseDepth(string shape, int depth, CancellationToken ct)
    {
        VocabularyFrame.Frame frame = VocabularyFrame.Build(shape, depth);
        await Assert.That(VocabularyFrame.MaxDepth(frame.Text))
            .IsEqualTo(depth)
            .Because($"{shape} at depth {depth}: {frame.Text.Length} bytes");
        await Assert.That(frame.Depth).IsEqualTo(depth);
        await Assert.That(frame.Path.Length).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
