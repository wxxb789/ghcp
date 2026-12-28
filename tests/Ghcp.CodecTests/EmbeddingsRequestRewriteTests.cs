using System.Text;
using Ghcp.Features.Embeddings;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EmbeddingsRequestRewriteTests
{
    private static string Rewrite(string json, bool bom = false)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] body = bom ? [0xEF, 0xBB, 0xBF, .. payload] : payload;
        EmbeddingsRequest request = EmbeddingsRequestValidator.Validate(body, "application/json");
        return Encoding.UTF8.GetString(EmbeddingsHandler.NormalizeRequest(request, body).Span);
    }

    [Test]
    public async Task StringInputBecomesSingleElementArray(CancellationToken ct)
    {
        _ = ct;
        await Assert.That(Rewrite("""{"input":"hello","model":"m","dimensions":8}"""))
            .IsEqualTo("""{"input":["hello"],"model":"m","dimensions":8}""");
    }

    [Test]
    public async Task ArrayInputBytesUnchanged(CancellationToken ct)
    {
        _ = ct;
        const string original = """{ "input" : [ "a" , "\u0062" ] , "model" : "m" }""";
        await Assert.That(Rewrite(original)).IsEqualTo(original);
    }

    [Test]
    public async Task UnknownFieldsPreserved(CancellationToken ct)
    {
        _ = ct;
        const string original = """{"model":"m","input":"x","extra":{"keep":[1,true,null],"name":"é"}}""";
        await Assert.That(Rewrite(original))
            .IsEqualTo("""{"model":"m","input":["x"],"extra":{"keep":[1,true,null],"name":"é"}}""");
    }

    [Test]
    public async Task DimensionsAndEncodingPreserved(CancellationToken ct)
    {
        _ = ct;
        const string original = """{"input":"x","model":"m","dimensions":2048,"encoding_format":"base64"}""";
        await Assert.That(Rewrite(original))
            .IsEqualTo("""{"input":["x"],"model":"m","dimensions":2048,"encoding_format":"base64"}""");
    }

    [Test]
    public async Task UserPreserved(CancellationToken ct)
    {
        _ = ct;
        const string original = """{"input":"x","model":"m","user":"user-1"}""";
        await Assert.That(Rewrite(original))
            .IsEqualTo("""{"input":["x"],"model":"m","user":"user-1"}""");
    }

    [Test]
    public async Task NumberLexemesPreservedOutsideInput(CancellationToken ct)
    {
        _ = ct;
        const string original = """{"input":"x","model":"m","dimensions":1e3,"custom":2.50}""";
        await Assert.That(Rewrite(original))
            .IsEqualTo("""{"input":["x"],"model":"m","dimensions":1e3,"custom":2.50}""");
    }

    [Test]
    public async Task EscapedStringsPreserved(CancellationToken ct)
    {
        _ = ct;
        const string original = """{"input":"a\"b\\c\nd\u0041","model":"m"}""";
        await Assert.That(Rewrite(original))
            .IsEqualTo("""{"input":["a\"b\\c\nd\u0041"],"model":"m"}""");
    }

    [Test]
    public async Task EmptyStringInputBecomesOneEmpty(CancellationToken ct)
    {
        _ = ct;
        await Assert.That(Rewrite("""{"input":"","model":"m"}"""))
            .IsEqualTo("""{"input":[""],"model":"m"}""");
        await Assert.That(Rewrite("""{"input":"x","model":"m"}""", bom: true))
            .IsEqualTo("""{"input":["x"],"model":"m"}""");
    }
}
