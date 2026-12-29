using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchmarkDotNet.Attributes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Sse;

namespace Ghcp.Benchmarks;

/// <summary>
/// The two per-request work units of the passthrough-patched Chat tier: the S1 request through the
/// whole <see cref="CopilotChatPatchPlan"/> op list, and one S2 chunk through the stream projection.
/// The plan is built once because it is a function of the facts scan, not of the request bytes; the
/// measured section is the rewrite, charged exactly as <c>GenerativePipelineRunner</c> charges it: a
/// fresh pooled buffer per request and no reuse of the projection's writer state beyond its instance.
/// </summary>
[MemoryDiagnoser]
public class JsonStreamRewriterBenchmarks : IDisposable
{
    private const byte RootContext = 1;
    private const byte ChoicesContext = 2;
    private const byte ChoiceContext = 3;
    private const byte DeltaContext = 4;
    private const byte OtherContext = 5;

    private byte[] _s1Request = [];
    private byte[] _s2Chunk = [];
    private byte[] _s2ExpectedContent = [];
    private CopilotChatPatchPlan _plan = null!;
    private RequestFacts? _facts;
    private CopilotChatStreamProjection _projection = null!;
    private byte[] _s3Request = [];
    private CopilotMessagesPatchPlan _s3Plan = null!;
    private RequestFacts? _s3Facts;

    [GlobalSetup]
    public void Setup()
    {
        string root = RepositoryRoot();
        _s1Request = File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", "s1", "request.json"));

        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(_s1Request, "application/json");
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("the S1 request does not pass chat validation");
        }

        OpenAiChatRequestFacts facts = validation.Facts;
        ModelResolutionResult resolution = new(facts.Model, facts.Model, model: null);
        _plan = CopilotChatPatchPlan.Build(facts, resolution, new CopilotRequestContext());
        _facts = facts.GenericFacts;

        // Parse the scenario with the product SSE reader, then add fields the projection must remove:
        // an unknown root field, an unknown choice field, an unknown delta field and a developer role.
        JsonObject frame = JsonNode.Parse(FirstDataFrame(Path.Combine(root, "bench", "scenarios", "s2", "response.sse")))!.AsObject();
        frame["service_tier"] = "default";
        JsonObject choice = frame["choices"]!.AsArray()[0]!.AsObject();
        choice["extra_choice"] = true;
        JsonObject delta = choice["delta"]!.AsObject();
        delta["role"] = "developer";
        delta["reasoning_opaque"] = "drop-me";
        // Escaped JSON content (quote, backslash and \uXXXX serialization) proves the projection check
        // compares decoded text rather than raw escaped bytes.
        delta["content"] = "tok-0000 \"quoted\" \\ path caf\u00e9";
        _s2ExpectedContent = Encoding.UTF8.GetBytes(delta["content"]!.GetValue<string>());
        _s2Chunk = Encoding.UTF8.GetBytes(frame.ToJsonString());
        _projection = new CopilotChatStreamProjection();

        _s3Request = File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", "s3", "request.json"));
        AnthropicMessagesValidationResult s3 = AnthropicMessagesRequestValidator.Validate(_s3Request, "application/json");
        if (s3.Error is not null || s3.Facts is null)
        {
            throw new InvalidOperationException("the S3 request does not pass messages validation");
        }

        _s3Plan = CopilotMessagesPatchPlan.Build(
            s3.Facts,
            new ModelResolutionResult(s3.Facts.Model, s3.Facts.Model, model: null),
            BenchModels.Claude(),
            new CopilotRequestContext(),
            anthropicBetaHeader: null);
        _s3Facts = s3.Facts.GenericFacts;
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    [Benchmark]
    public int S1RequestThroughFullPlan()
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _s1Request.Length + 64));

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(_s1Request, _plan.RequestOps, _facts, headers: null, buffer);

        ReadOnlyMemory<byte> body = rewritten.Body;
        if (!rewritten.BodyChanged || !HasCacheControl(body.Span))
        {
            throw new InvalidOperationException("the CopilotChatWire plan did not rewrite the S1 request");
        }

        return body.Length;
    }

    [Benchmark]
    public int S3RequestThroughFullPlan()
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _s3Request.Length + 64));

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            _s3Request,
            _s3Plan.RequestOps,
            _s3Facts,
            headers: null,
            buffer);
        return rewritten.Body.Length;
    }

    [Benchmark]
    public int S3RewriteDocumentTotal()
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(_s3Request, rejectDuplicateKeys: true);
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteDocument(
            parsed.Root!,
            _s3Request,
            parsed.HadBom,
            _s3Plan.RequestOps,
            _s3Facts);
        return rewritten.Body.Length;
    }

    [Benchmark]
    public int S2ChunkProjection()
    {
        if (!_projection.TryProject(_s2Chunk, out ReadOnlyMemory<byte> projected)
            || !VerifyProjection(projected.Span, _s2ExpectedContent))
        {
            throw new InvalidOperationException("the S2 chunk did not project to the expected structure");
        }

        return projected.Length;
    }

    // The S1 input has no checkpoint property; only the request rewrite can introduce it.
    private static bool HasCacheControl(ReadOnlySpan<byte> body)
    {
        var reader = new Utf8JsonReader(body);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("copilot_cache_control"u8))
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] FirstDataFrame(string path)
    {
        byte[] payload = File.ReadAllBytes(path);
        SequenceReader<byte> reader = new(new ReadOnlySequence<byte>(payload));
        using SseFrameReader frameReader = new();

        while (frameReader.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            if (!frame.Data.IsEmpty)
            {
                return frame.Data.ToArray();
            }
        }

        throw new InvalidOperationException("bench/scenarios/s2/response.sse has no data frame");
    }

    private static bool VerifyProjection(ReadOnlySpan<byte> projected, ReadOnlySpan<byte> expectedContent)
    {
        var reader = new Utf8JsonReader(projected);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        Span<byte> contexts = stackalloc byte[16];
        contexts[0] = RootContext;
        int depth = 1;
        bool pendingValue = false;
        bool expectContent = false;
        byte nextContext = OtherContext;
        bool sawChoices = false;
        bool sawDelta = false;
        bool sawContent = false;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    if (pendingValue || expectContent || depth == 0)
                    {
                        return false;
                    }

                    byte context = contexts[depth - 1];
                    if (context == RootContext)
                    {
                        if (!IsRootKey(ref reader))
                        {
                            return false;
                        }

                        if (reader.ValueTextEquals("choices"u8))
                        {
                            sawChoices = true;
                            nextContext = ChoicesContext;
                        }
                        else
                        {
                            nextContext = OtherContext;
                        }
                    }
                    else if (context == ChoiceContext)
                    {
                        if (!IsChoiceKey(ref reader))
                        {
                            return false;
                        }

                        if (reader.ValueTextEquals("delta"u8))
                        {
                            sawDelta = true;
                            nextContext = DeltaContext;
                        }
                        else
                        {
                            nextContext = OtherContext;
                        }
                    }
                    else if (context == DeltaContext)
                    {
                        if (!IsDeltaKey(ref reader) || reader.ValueTextEquals("role"u8))
                        {
                            return false;
                        }

                        if (reader.ValueTextEquals("content"u8))
                        {
                            expectContent = true;
                        }

                        nextContext = OtherContext;
                    }
                    else if (context == OtherContext)
                    {
                        nextContext = OtherContext;
                    }
                    else
                    {
                        return false;
                    }

                    pendingValue = true;
                    break;

                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    if (expectContent || depth >= contexts.Length)
                    {
                        return false;
                    }

                    byte childContext;
                    if (pendingValue)
                    {
                        if (nextContext == ChoicesContext && reader.TokenType != JsonTokenType.StartArray)
                        {
                            return false;
                        }

                        if (nextContext == DeltaContext && reader.TokenType != JsonTokenType.StartObject)
                        {
                            return false;
                        }

                        childContext = nextContext;
                        pendingValue = false;
                    }
                    else if (contexts[depth - 1] == ChoicesContext && reader.TokenType == JsonTokenType.StartObject)
                    {
                        childContext = ChoiceContext;
                    }
                    else if (contexts[depth - 1] == OtherContext)
                    {
                        childContext = OtherContext;
                    }
                    else
                    {
                        return false;
                    }

                    contexts[depth] = childContext;
                    depth++;
                    break;

                case JsonTokenType.String:
                    if (expectContent)
                    {
                        if (!reader.ValueTextEquals(expectedContent))
                        {
                            return false;
                        }

                        expectContent = false;
                        pendingValue = false;
                        sawContent = true;
                    }
                    else if (pendingValue)
                    {
                        pendingValue = false;
                    }

                    break;

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (pendingValue || expectContent || depth == 0)
                    {
                        return false;
                    }

                    depth--;
                    break;

                default:
                    if (expectContent)
                    {
                        return false;
                    }

                    if (pendingValue)
                    {
                        pendingValue = false;
                    }

                    break;
            }
        }

        return depth == 0 && sawChoices && sawDelta && sawContent;
    }

    private static bool IsRootKey(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("id"u8)
        || reader.ValueTextEquals("object"u8)
        || reader.ValueTextEquals("created"u8)
        || reader.ValueTextEquals("model"u8)
        || reader.ValueTextEquals("system_fingerprint"u8)
        || reader.ValueTextEquals("usage"u8)
        || reader.ValueTextEquals("choices"u8);

    private static bool IsChoiceKey(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("index"u8)
        || reader.ValueTextEquals("finish_reason"u8)
        || reader.ValueTextEquals("logprobs"u8)
        || reader.ValueTextEquals("delta"u8);

    private static bool IsDeltaKey(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("role"u8)
        || reader.ValueTextEquals("content"u8)
        || reader.ValueTextEquals("reasoning_text"u8)
        || reader.ValueTextEquals("tool_calls"u8);

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("could not locate the repository root above " + AppContext.BaseDirectory);
    }

    public void Dispose()
    {
        _projection?.Dispose();
        GC.SuppressFinalize(this);
    }
}
