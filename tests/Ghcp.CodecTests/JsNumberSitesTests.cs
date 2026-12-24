using System.Text;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.JsJson;

namespace Ghcp.CodecTests;

/// <summary>
/// One number set per legacy JS-number site, 5 cases each: the subagent marker scalar, the DOM clamp and
/// the stream clamp. Bounds and elements are chosen so every case re-emits bytes, and the expected text
/// is ECMAScript's Number::toString output rather than .NET's.
/// </summary>
public sealed class JsNumberSitesTests
{
    public static IEnumerable<(string Input, string Expected)> MarkerCases() =>
    [
        ("9007199254740991", "9007199254740991"),
        ("9007199254740992", "9007199254740992"),
        ("12345678901234567", "12345678901234568"),
        ("1E-07", "1e-7"),
        ("1.5e300", "1.5e+300"),
    ];

    public static IEnumerable<(string Element, string? Minimum, string? Maximum, string Expected)> ClampCases() =>
    [
        ("-1", "9007199254740991", null, "9007199254740991"),
        ("0", "12345678901234567", null, "12345678901234568"),
        ("0", "1e-7", null, "1e-7"),
        ("2e21", null, "1e21", "1e+21"),
        ("1.6e300", null, "1.5e300", "1.5e+300"),
    ];

    [Test, MethodDataSource(nameof(MarkerCases)), Timeout(10_000)]
    public async Task MarkerScalarMatchesJavaScript(string input, string expected, CancellationToken ct)
    {
        double value = double.Parse(input, System.Globalization.CultureInfo.InvariantCulture);
        await Assert.That(SubagentMarkerValue.JsNumber(value)).IsEqualTo(expected);
        await Assert.That(JsNumberText.Format(value)).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(ClampCases)), Timeout(10_000)]
    public async Task DomClampReemitsJavaScriptBytes(string element, string? minimum, string? maximum, string expected, CancellationToken ct)
    {
        (byte[] body, JsonRewriteOp op) = ClampOp(element, minimum, maximum);
        JsonRewriteNode root = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false).Root!;
        JsonRewriteResult result = JsonStreamRewriter.RewriteDocument(root, body, hadBom: false, [op]);
        await Assert.That(result.BodyChanged).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(result.Body.Span)).IsEqualTo($"{{\"v\":{expected}}}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(ClampCases)), Timeout(10_000)]
    public async Task StreamClampReemitsJavaScriptBytes(string element, string? minimum, string? maximum, string expected, CancellationToken ct)
    {
        (byte[] body, JsonRewriteOp op) = ClampOp(element, minimum, maximum);
        JsonRewriteResult result = JsonStreamRewriter.Rewrite(body, [op]);
        await Assert.That(result.BodyChanged).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(result.Body.Span)).IsEqualTo($"{{\"v\":{expected}}}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static (byte[] Body, JsonRewriteOp Op) ClampOp(string element, string? minimum, string? maximum)
    {
        double? min = minimum is null ? null : double.Parse(minimum, System.Globalization.CultureInfo.InvariantCulture);
        double? max = maximum is null ? null : double.Parse(maximum, System.Globalization.CultureInfo.InvariantCulture);
        byte[] body = Encoding.UTF8.GetBytes($"{{\"v\":{element}}}");
        return (body, JsonRewriteOp.ClampNumber("v", min, max));
    }
}
