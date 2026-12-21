namespace Ghcp.CodecTests;

public sealed class JsJsonNumberSyntaxTests
{
    public static IEnumerable<int> Rows() => JsJsonTests.NumberRows(useCutoverCases: true);

    [Test, MethodDataSource(nameof(Rows)), Timeout(10_000)]
    public Task DecimalAndExponentCutoverMatchesOracle(int index, CancellationToken ct) => JsJsonTests.AssertNumberAsync(index);
}
