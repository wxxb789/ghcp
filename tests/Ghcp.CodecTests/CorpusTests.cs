using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class CorpusTests
{
    internal static string SyntheticDirectory => FixtureJson.FixtureDirectory("Corpus", "messages", "synthetic");

    public static IEnumerable<(string Kind, string Name)> Cases()
    {
        const string suffix = ".oracle.json";
        string directory = SyntheticDirectory;
        string[] paths = Directory.GetFiles(directory, "*" + suffix, SearchOption.AllDirectories);
        if (paths.Length == 0)
        {
            throw new InvalidDataException("No synthetic corpus cases were found.");
        }

        Array.Sort(paths, StringComparer.Ordinal);
        return paths.Select(path => ("synthetic", Path.GetRelativePath(directory, path)[..^suffix.Length]));
    }

    [Test, Timeout(10_000)]
    public async Task ReplaysEverySyntheticRequest(CancellationToken ct)
    {
        string directory = SyntheticDirectory;
        string[] requests = Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
            .Where(static path => !Path.HasExtension(Path.GetFileNameWithoutExtension(path)))
            .Select(path => Path.ChangeExtension(Path.GetRelativePath(directory, path), null))
            .Order(StringComparer.Ordinal).ToArray();
        string[] replayed = Cases().Select(static item => item.Name).Order(StringComparer.Ordinal).ToArray();
        await Assert.That(replayed.Length).IsGreaterThanOrEqualTo(28);
        await Assert.That(replayed.Length).IsEqualTo(requests.Length);
        await Assert.That(replayed.SequenceEqual(requests, StringComparer.Ordinal)).IsTrue();
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task RequestMatchesOracle(string kind, string name, CancellationToken ct)
    {
        string prefix = Path.Combine(SyntheticDirectory, name);
        using JsonDocument metadata = FixtureJson.ReadDocument(prefix + ".meta.json");
        using JsonDocument oracle = FixtureJson.ReadDocument(prefix + ".oracle.json");
        JsonElement meta = metadata.RootElement;
        JsonElement expected = FixtureJson.ApplyDeltaPatches(oracle.RootElement, meta.GetProperty("deltas"));
        bool acceptToolReference = meta.TryGetProperty("acceptToolReference", out JsonElement accept)
            && accept.ValueKind == JsonValueKind.True;

        byte[] body = await File.ReadAllBytesAsync(prefix + ".json", ct);
        using var stream = new MemoryStream(body, writable: false);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
                lease.Memory, "application/json", acceptToolReference);
            ProxyError? error = validation.Error;
            CopilotChatEncodedRequest? encoded = null;
            if (error is null)
            {
                AnthropicMessagesRequestFacts facts = validation.Facts!;
                var profile = new ModelProfile(new CopilotModel { SupportedEndpoints = ["/chat/completions"] });
                WireSelection selected = WireSelector.Select(ClientProtocol.AnthropicMessages, facts.GenericFacts, profile);
                await Assert.That(selected.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
                await Assert.That(selected.Decision.Tier).IsEqualTo(PassthroughTier.Translated);
                error = selected.Rejection;
                if (error is null)
                {
                    try
                    {
                        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, new CopilotRequestContext());
                        encoded = CopilotChatRequestEncoder.Encode(request);
                    }
                    catch (ConversationTranslationException rejected)
                    {
                        error = new AnthropicMessagesAdapter().MapTranslationFailure(rejected, UpstreamWire.CopilotChat);
                    }
                    catch (ProxyErrorException rejected)
                    {
                        error = rejected.Error;
                    }
                }
            }

            int status = error?.HttpStatus ?? 200;
            await Assert.That(status).IsEqualTo(meta.GetProperty("expectedStatus").GetInt32());
            int upstreamCalls = encoded is null ? 0 : 1;
            await Assert.That(upstreamCalls).IsEqualTo(meta.GetProperty("upstreamCalls").GetInt32());
            if (error is not null)
            {
                string? semanticField = meta.GetProperty("semanticField").GetString();
                await Assert.That(status).IsEqualTo(400).Because(name);
                await Assert.That(SemanticFieldList.Fields.Values.Any(entry => entry.Path == semanticField && entry.Code == error.Code))
                    .IsTrue().Because($"{name}: {error.Code} must reject the declared semantic field {semanticField}");
                var bytes = new ArrayBufferWriter<byte>();
                using (var writer = new Utf8JsonWriter(bytes))
                {
                    ProxyErrorBody.WriteAnthropic(writer, error, ProxyErrorBody.TypeFor(error));
                }

                using JsonDocument rejection = JsonDocument.Parse(bytes.WrittenMemory);
                await Assert.That(FixtureJson.CanonicalEqual(rejection.RootElement, expected)).IsTrue().Because(name);
                return;
            }

            using JsonDocument checkedIn = FixtureJson.ReadDocument(prefix + ".out.chat.json");
            await Assert.That(FixtureJson.CanonicalEqual(checkedIn.RootElement, expected)).IsTrue().Because(name);
            CopilotChatEncodedRequest upstream = encoded ?? throw new InvalidOperationException("Accepted corpus request produced no Chat payload.");
            using JsonDocument actual = JsonDocument.Parse(upstream.Body);
            await Assert.That(FixtureJson.CanonicalEqual(actual.RootElement, checkedIn.RootElement)).IsTrue().Because(name);

            string[] expectedEffects = meta.GetProperty("effects").EnumerateObject()
                .SelectMany(static entry => Enumerable.Repeat(entry.Name, entry.Value.GetInt32()))
                .Order(StringComparer.Ordinal).ToArray();
            string[] actualEffects = upstream.Effects.Order(StringComparer.Ordinal).ToArray();
            await Assert.That(actualEffects.SequenceEqual(expectedEffects, StringComparer.Ordinal)).IsTrue()
                .Because($"{name}: expected [{string.Join(", ", expectedEffects)}], got [{string.Join(", ", actualEffects)}]");
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }
}
