using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ToolSchemaAnnotationTests
{
    private const string SurrogateCatalog =
        """[{"id":"surrogate","vendor":"OpenAI","name":"Surrogate","supported_endpoints":["/responses"]}]""";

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

    [Test]
    public async Task EscapedLoneSurrogatePropertyNameTakesTheParsingPath(CancellationToken ct)
    {
        // ValueTextEquals throws InvalidOperationException for an escaped lone surrogate; the scan
        // must send these names to the parsing path instead of escaping through Encode.
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation(
            """{"type":"object","properties":{"\ud800":{"type":"string"}}}"""u8)).IsTrue();
        await Assert.That(JsonRewriteResponsesProducers.ContainsSchemaAnnotation(
            """{"type":"object","title":"t","properties":{"\ud800":{"type":"string"}}}"""u8)).IsTrue();
    }

    [Test]
    public async Task LoneSurrogateToolSchemaPropertyNameEncodesAndForwardsVerbatim(CancellationToken ct)
    {
        foreach (string title in new[] { "", "\"title\":\"t\"," })
        {
            string bodyText =
                "{\"model\":\"surrogate\",\"max_tokens\":16,\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}],"
                + "\"tools\":[{\"name\":\"lookup\",\"input_schema\":{\"type\":\"object\"," + title
                + "\"properties\":{\"\\ud800\":{\"type\":\"string\"}}}}]}";
            byte[] body = Encoding.UTF8.GetBytes(bodyText);
            AnthropicMessagesValidationResult validation =
                AnthropicMessagesRequestValidator.Validate(body, "application/json", acceptToolReference: false);
            await Assert.That(validation.Error).IsNull().Because($"validation failed: {validation.Error?.Message}");
            AnthropicMessagesRequestFacts facts = validation.Facts!;
            ModelProfile profile = await ProfileAsync(ct);

            using var stream = new MemoryStream(body, writable: false);
            PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
            try
            {
                using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
                ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                    lease,
                    facts,
                    facts.Model,
                    CopilotRequestContext.Read(new HeaderDictionary()));
                CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, profile);

                string prePlan = Encoding.UTF8.GetString(encoded.Body.Span);
                await Assert.That(prePlan.Contains("\"\\ud800\"", StringComparison.Ordinal)).IsTrue().Because(prePlan);
                await Assert.That(prePlan.Contains("\"lookup\"", StringComparison.Ordinal)).IsTrue().Because(prePlan);

                CopilotResponsesPatchPlan plan =
                    CopilotResponsesPatchPlan.BuildTranslated(encoded.Facts, profile, new CopilotRequestContext());
                using var buffer = new JsonRewriteBuffer(Math.Max(256, encoded.Body.Length + 64));
                JsonRewriteResult forwarded = JsonStreamRewriter.RewriteInto(
                    encoded.Body, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
                string forwardedText = Encoding.UTF8.GetString(forwarded.Body.Span);
                await Assert.That(forwardedText.Contains("\"\\ud800\"", StringComparison.Ordinal)).IsTrue().Because(forwardedText);
            }
            finally
            {
                await pipe.CompleteAsync();
            }
        }
    }

    private static async Task<ModelProfile> ProfileAsync(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"data\":" + SurrogateCatalog + "}", Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalog.InitializeAsync(ct);
        ModelResolutionResult resolution = new ModelResolver(CodecRuntimeFixture.Accessor(catalog))
            .Resolve("surrogate", ModelResolutionScope.Messages);
        return new ModelProfile(resolution.Model, resolution.Reason);
    }
}
