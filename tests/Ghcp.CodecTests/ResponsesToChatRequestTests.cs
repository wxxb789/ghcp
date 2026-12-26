using System.Text;
using System.Text.Json;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

public sealed class ResponsesToChatRequestTests
{
    public static IEnumerable<string> CaseNames() =>
        ResponsesChatBridgeFixture.Names(".", "*.in.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = ResponsesChatBridgeFixture.DirectoryPath();
        string basePath = Path.Combine(directory, caseName);
        byte[] body = await File.ReadAllBytesAsync(basePath + ".in.json", ct);
        using JsonDocument meta = FixtureJson.ReadDocument(basePath + ".meta.json");
        JsonElement root = meta.RootElement;
        bool useFunctionApplyPatch = !root.TryGetProperty("useFunctionApplyPatch", out JsonElement patchFlag)
            || patchFlag.GetBoolean();

        OpenAiResponsesValidationResult validation =
            ResponsesChatBridgeFixture.Validate(body, useFunctionApplyPatch);
        bool validatorFirst = root.TryGetProperty("validatorFirst", out JsonElement vf) && vf.GetBoolean();
        string errorPath = basePath + ".error.json";
        if (validatorFirst)
        {
            await Assert.That(validation.Error).IsNotNull().Because(caseName);
            ProxyError error = validation.Error!;
            await Assert.That(error.HttpStatus).IsEqualTo(400).Because(caseName);
            await Assert.That(ProxyErrorBody.TypeFor(error)).IsEqualTo("invalid_request_error").Because(caseName);
            await Assert.That(error.Message).IsEqualTo("Invalid request payload").Because(caseName);
            await Assert.That(error.Param).IsEqualTo("openai.responses").Because(caseName);
            return;
        }

        await Assert.That(validation.Error).IsNull().Because(caseName);
        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResponsesChatBridgeFixture.ResolveAsync(
            root,
            facts.Model,
            ModelResolutionScope.Responses,
            ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        var context = ResponsesChatBridgeFixture.Context(root.GetProperty("inboundHeaders"));
        using RequestBufferLease lease = await ResponsesChatBridgeFixture.LeaseAsync(body, ct);

        ResponsesChatBridgeEncoded? encoded = null;
        ProxyErrorException? rejection = null;
        try
        {
            encoded = ResponsesChatBridgeRequest.Encode(
                lease,
                facts,
                profile,
                resolution,
                context,
                useFunctionApplyPatch);
        }
        catch (ProxyErrorException exception)
        {
            rejection = exception;
        }

        if (rejection is not null)
        {
            await Assert.That(File.Exists(errorPath)).IsTrue()
                .Because($"{caseName}: unexpected rejection {rejection.Error.Message}");
            using JsonDocument expected = FixtureJson.ReadDocument(errorPath);
            JsonElement fixture = expected.RootElement;
            ProxyError error = rejection.Error;
            await Assert.That(error.HttpStatus).IsEqualTo(fixture.GetProperty("status").GetInt32()).Because(caseName);
            await Assert.That(ProxyErrorBody.TypeFor(error)).IsEqualTo(fixture.GetProperty("type").GetString()).Because(caseName);
            await Assert.That(error.Code).IsEqualTo(fixture.GetProperty("code").GetString()).Because(caseName);
            await Assert.That(error.Param).IsEqualTo(fixture.GetProperty("param").GetString()).Because(caseName);
            await Assert.That(error.Message).IsEqualTo(fixture.GetProperty("message").GetString()).Because(caseName);
            return;
        }

        await Assert.That(File.Exists(errorPath)).IsFalse().Because($"{caseName}: expected a rejection");
        string actual = Encoding.UTF8.GetString(encoded!.Encoded.Body.Span);
        string expectedBody = await File.ReadAllTextAsync(basePath + ".out.chat.json", ct);
        await Assert.That(FixtureJson.CanonicalEqual(JsonElement.Parse(actual), JsonElement.Parse(expectedBody)))
            .IsTrue()
            .Because($"{caseName}: actual {actual} expected {expectedBody}");

        string effectsPath = basePath + ".effects.json";
        var expectedEffects = new Dictionary<string, int>(StringComparer.Ordinal);
        if (File.Exists(effectsPath))
        {
            using JsonDocument effects = FixtureJson.ReadDocument(effectsPath);
            foreach (JsonProperty property in effects.RootElement.EnumerateObject())
            {
                expectedEffects[property.Name] = property.Value.GetInt32();
            }
        }

        var actualEffects = encoded.Effects
            .GroupBy(static item => item, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);
        await Assert.That(string.Join("\n", actualEffects.OrderBy(static item => item.Key, StringComparer.Ordinal).Select(static item => $"{item.Key}={item.Value}")))
            .IsEqualTo(string.Join("\n", expectedEffects.OrderBy(static item => item.Key, StringComparer.Ordinal).Select(static item => $"{item.Key}={item.Value}")))
            .Because(caseName);

        if (root.TryGetProperty("upstreamHeaders", out JsonElement headers))
        {
            var encodedHeaders = new Dictionary<string, string>(encoded.Encoded.Headers, StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in headers.EnumerateObject())
            {
                if (property.Name == "x-interaction-id")
                {
                    await Assert.That(encodedHeaders.ContainsKey(property.Name)).IsTrue().Because(caseName);
                    await Assert.That(encodedHeaders[property.Name].Length).IsGreaterThan(8).Because(caseName);
                    continue;
                }

                await Assert.That(encodedHeaders.TryGetValue(property.Name, out string? value)).IsTrue()
                    .Because($"{caseName}: {property.Name}");
                await Assert.That(value).IsEqualTo(property.Value.GetString()).Because($"{caseName}: {property.Name}");
            }
        }
    }
}
