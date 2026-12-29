using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ToolSchemaAnnotationTests
{
    [Test]
    public async Task AnnotationAnywhereIsDetected(CancellationToken ct)
    {
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation("""{"properties":{"x":{"title":"t"}}}"""u8)).IsTrue();
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation("""{"format":"date"}"""u8)).IsTrue();
    }

    [Test]
    public async Task EscapedAnnotationNameIsDetected(CancellationToken ct)
    {
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation("""{"\u0024schema":"x"}"""u8)).IsTrue();
    }

    [Test]
    public async Task AnnotationTextInsideAStringValueIsNotAProperty(CancellationToken ct)
    {
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation("""{"description":"the $schema keyword","properties":{"a":{"type":"string"}}}"""u8)).IsFalse();
    }

    [Test]
    public async Task MalformedSchemaTakesTheParsingPath(CancellationToken ct)
    {
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation("""{"type":"""u8)).IsTrue();
    }
}
