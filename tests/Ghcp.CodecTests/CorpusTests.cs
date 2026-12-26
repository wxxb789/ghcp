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

    internal static string ClaudeCodeDirectory => FixtureJson.FixtureDirectory("Corpus", "messages", "claude-code");

    internal static string DirectoryFor(string kind) => kind == "claude-code" ? ClaudeCodeDirectory : SyntheticDirectory;

    /// Design deltas that explain why a recorded key does not survive into the Chat body under the same name.
    /// Any other missing key must be counted by an effect; KeepNoRecordedDropSilent asserts that.
    private static readonly Dictionary<string, string> RecordedKeyDeltas = new(StringComparer.Ordinal)
    {
        ["stream"] = "the wire carries streaming; the Chat body has stream and stream_options",
        ["max_tokens"] = "decision 15: the Chat body sends max_completion_tokens",
        ["system"] = "the system prompt is carried as the leading system message",
        ["metadata"] = "metadata.user_id becomes the Chat user field",
        ["thinking"] = "thinking becomes reasoning_effort and thinking_budget",
        ["image"] = "a Messages image block becomes a Chat image_url part inside the message content",
    };

    public static IEnumerable<(string Kind, string Name)> Cases()
    {
        return AllCases();
    }

    public static IEnumerable<string> ClaudeCodeCases() =>
        AllCases().Where(static item => item.Kind == "claude-code").Select(static item => item.Name);

    private static List<(string Kind, string Name)> AllCases()
    {
        const string suffix = ".oracle.json";
        var cases = new List<(string Kind, string Name)>();

        foreach (string kind in new[] { "synthetic", "claude-code" })
        {
            string directory = DirectoryFor(kind);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            string[] paths = Directory.GetFiles(directory, "*" + suffix, SearchOption.AllDirectories);
            Array.Sort(paths, StringComparer.Ordinal);
            cases.AddRange(paths.Select(path => (kind, Path.GetRelativePath(directory, path)[..^suffix.Length])));
        }

        if (cases.Count == 0)
        {
            throw new InvalidDataException("No corpus cases were found.");
        }

        return cases;
    }

    [Test, Timeout(10_000)]
    public async Task ReplaysEveryCommittedRequest(CancellationToken ct)
    {
        await Task.CompletedTask;

        foreach (string kind in new[] { "synthetic", "claude-code" })
        {
            string directory = DirectoryFor(kind);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            string[] requests = Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
                .Where(static path => !Path.GetFileName(path).Contains(".meta.", StringComparison.Ordinal)
                    && !Path.GetFileName(path).Contains(".oracle.", StringComparison.Ordinal)
                    && !Path.GetFileName(path).Contains(".out.", StringComparison.Ordinal))
                .Select(path => Path.GetRelativePath(directory, path)[..^".json".Length])
                .Order(StringComparer.Ordinal).ToArray();
            string[] replayed = Cases().Where(item => item.Kind == kind).Select(static item => item.Name)
                .Order(StringComparer.Ordinal).ToArray();
            await Assert.That(replayed.SequenceEqual(requests, StringComparer.Ordinal)).IsTrue().Because(kind);
        }

        int synthetic = Cases().Count(static item => item.Kind == "synthetic");
        int recorded = Cases().Count(static item => item.Kind == "claude-code");
        await Assert.That(synthetic).IsGreaterThanOrEqualTo(28);
        await Assert.That(recorded).IsGreaterThanOrEqualTo(40);

        using JsonDocument manifest = FixtureJson.ReadDocument(
            Path.Combine(FixtureJson.FixtureDirectory("Corpus"), "corpus-manifest.json"));
        await Assert.That(recorded)
            .IsEqualTo(manifest.RootElement.GetProperty("counts").GetProperty("messages/claude-code").GetInt32());
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task RequestMatchesOracle(string kind, string name, CancellationToken ct)
    {
        string prefix = Path.Combine(DirectoryFor(kind), name);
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
                // The recorded request names its model; the real catalog lists that model, so resolve it as itself.
                var profile = new ModelProfile(
                    new CopilotModel
                    {
                        Id = JsonElement.Parse("\"" + facts.Model + "\""),
                        SupportedEndpoints = ["/chat/completions"],
                    });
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

            // A recorded case has no independently authored effect counts: ghc-proxy does not emit our effect
            // strings. Its meta says so, and the no-silent-drop check below carries the fidelity assertion.
            bool effectsAuthored = !(meta.TryGetProperty("effectsSource", out JsonElement source)
                && source.GetString() == "pipeline");
            string[] expectedEffects = effectsAuthored
                ? meta.GetProperty("effects").EnumerateObject()
                    .SelectMany(static entry => Enumerable.Repeat(entry.Name, entry.Value.GetInt32()))
                    .Order(StringComparer.Ordinal).ToArray()
                : [];
            string[] actualEffects = upstream.Effects.Order(StringComparer.Ordinal).ToArray();
            if (effectsAuthored)
            {
                await Assert.That(actualEffects.SequenceEqual(expectedEffects, StringComparer.Ordinal)).IsTrue()
                    .Because($"{name}: expected [{string.Join(", ", expectedEffects)}], got [{string.Join(", ", actualEffects)}]");
            }

            if (kind == "claude-code")
            {
                // A recorded key that the Chat body does not carry must be counted by an effect or be a committed
                // design delta: a recorded drop is never silent.
                foreach (JsonElement entry in meta.GetProperty("dropped").EnumerateArray())
                {
                    string key = entry.GetString()!;
                    bool counted = actualEffects.Any(effect => effect.Contains(key, StringComparison.Ordinal));
                    await Assert.That(counted || RecordedKeyDeltas.ContainsKey(key)).IsTrue()
                        .Because($"{name}: {key} is neither carried by the Chat body nor counted by an effect");
                }
            }
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }
}
