using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

/// <summary>
/// One case per request row and declared extra of the reference's Responses translation tables:
/// the encoded body after <see cref="CopilotResponsesPatchPlan.BuildTranslated"/> plus the counted
/// losses, or the pre-dispatch rejection, or the validator outcome the row proves.
/// </summary>
public sealed class MessagesToResponsesRequestTests
{
    private static string DirectoryPath => FixtureJson.FixtureDirectory("MessagesToResponses");

    public static IEnumerable<string> CaseNames()
    {
        foreach (string path in System.IO.Directory
            .GetFiles(DirectoryPath, "*.in.json")
            .OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(DirectoryPath, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, caseName + ".meta.json"));
        ModelProfile profile = await ProfileAsync(meta.RootElement, ct);

        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesValidationResult validation =
                AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json", acceptToolReference: false);
            if (validation.Error is { } validationError)
            {
                // A row the Messages validator rejects can never reach this cell.
                await Assert.That(validationError.HttpStatus).IsEqualTo(400).Because(caseName);
                await Assert.That(meta.RootElement.TryGetProperty("notApplicable", out _))
                    .IsTrue().Because($"{caseName}: the reference accepted a request ghcp rejects");
                await Assert.That(meta.RootElement.GetProperty("expectedStatus").GetInt32()).IsEqualTo(400).Because(caseName);
                return;
            }

            AnthropicMessagesRequestFacts facts = validation.Facts!;
            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                lease, facts, facts.Model, CopilotRequestContext.Read(new HeaderDictionary()));

            ProxyError? rejection = null;
            CopilotResponsesEncodedRequest? encoded = null;
            try
            {
                encoded = CopilotResponsesRequestEncoder.Encode(request, profile);
            }
            catch (ConversationTranslationException failure)
            {
                rejection = new AnthropicMessagesAdapter().MapTranslationFailure(failure, UpstreamWire.CopilotResponses);
            }

            string errorPath = Path.Combine(DirectoryPath, caseName + ".error.json");
            if (rejection is { } error)
            {
                await Assert.That(File.Exists(errorPath)).IsTrue().Because($"{caseName}: unexpected rejection {error.Message}");
                using JsonDocument expected = FixtureJson.ReadDocument(errorPath);
                JsonElement fixture = expected.RootElement;
                await Assert.That(error.HttpStatus).IsEqualTo(fixture.GetProperty("status").GetInt32()).Because(caseName);
                await Assert.That(error.Code).IsEqualTo(fixture.GetProperty("code").GetString()).Because(caseName);
                await Assert.That(error.Param).IsNull().Because(caseName);
                await Assert.That(ProxyErrorBody.TypeFor(error)).IsEqualTo(fixture.GetProperty("type").GetString()).Because(caseName);
                return;
            }

            await Assert.That(File.Exists(errorPath)).IsFalse().Because($"{caseName}: expected a rejection");
            CopilotResponsesEncodedRequest result = encoded!;

            // The encoder keeps the assistant `phase`; only op 8 of BuildTranslated filters it, so the
            // pre-plan body of a turn with assistant text still carries it.
            bool assistantText = request.Turns.Any(turn =>
                turn.Role == ConversationRole.Assistant && turn.Parts.Any(part => part is ConversationPart.TextPart));
            string prePlan = Encoding.UTF8.GetString(result.Body.Span);
            await Assert.That(prePlan.Contains("\"phase\"", StringComparison.Ordinal))
                .IsEqualTo(assistantText)
                .Because($"{caseName}: pre-plan phase");

            var planFacts = result.Facts;
            if (facts.Marker is { } marker)
            {
                planFacts = planFacts with { Marker = marker };
            }

            CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildTranslated(planFacts, profile, new CopilotRequestContext());
            using var buffer = new JsonRewriteBuffer(Math.Max(256, result.Body.Length + 64));
            JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
                result.Body, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
            string actual = Encoding.UTF8.GetString(rewritten.Body.Span);
            await Assert.That(actual.Contains("\"phase\"", StringComparison.Ordinal))
                .IsFalse()
                .Because($"{caseName}: op 8 drops phase");
            string expectedBody = await File.ReadAllTextAsync(Path.Combine(DirectoryPath, caseName + ".out.responses.json"), ct);
            await Assert.That(FixtureJson.CanonicalEqual(actual, expectedBody))
                .IsTrue()
                .Because($"{caseName}: actual {actual} expected {expectedBody}");

            await AssertEffectsAsync(caseName, result.Effects.Concat(plan.Effects).ToArray());
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static async Task AssertEffectsAsync(string caseName, string[] actual)
    {
        string effectsPath = Path.Combine(DirectoryPath, caseName + ".effects.json");
        var recorded = new Dictionary<string, int>(StringComparer.Ordinal);
        if (File.Exists(effectsPath))
        {
            using JsonDocument document = FixtureJson.ReadDocument(effectsPath);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                recorded[property.Name] = property.Value.GetInt32();
            }
        }

        var counts = actual.GroupBy(static effect => effect, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);
        foreach ((string effect, int count) in recorded)
        {
            await Assert.That(counts.TryGetValue(effect, out int actualCount) ? actualCount : 0)
                .IsEqualTo(count).Because($"{caseName}: {effect}");
        }

        foreach ((string effect, int count) in counts)
        {
            if (recorded.ContainsKey(effect))
            {
                continue;
            }

            bool structural = effect.StartsWith("responses.phase_filtered:", StringComparison.Ordinal)
                || effect == "responses.parameter_filter:2"
                || effect == "responses.output_tokens_raised";
            await Assert.That(structural).IsTrue().Because($"{caseName}: unexpected effect {effect} x{count}");
        }
    }

    private static async Task<ModelProfile> ProfileAsync(JsonElement meta, CancellationToken ct)
    {
        string modelsJson = "{\"data\":" + meta.GetProperty("catalog").GetRawText() + "}";
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalog.InitializeAsync(ct);
        string fixtureModel = meta.GetProperty("catalog")[0].GetProperty("id").GetString()!;
        ModelResolutionResult resolution = new ModelResolver(CodecRuntimeFixture.Accessor(catalog))
            .Resolve(fixtureModel, ModelResolutionScope.Messages);
        return new ModelProfile(resolution.Model, resolution.Reason);
    }
}
