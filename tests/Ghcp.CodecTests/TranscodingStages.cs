using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonProbe;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>
/// The synchronous CPU stages of each budgeted scenario, calling the product's types in the order
/// <c>GenerativePipelineRunner</c> and <c>MessagesCountTokensHandler</c> do. No host and no socket.
/// </summary>
internal sealed class TranscodingStages : IDisposable
{
    private const string ContentType = "application/json";

    private static readonly ModelProfile Claude = Profile(
        "claude-sonnet-4.5", 64000, ["/chat/completions", "/v1/messages"], adaptive: true);

    private static readonly ModelProfile Gpt = Profile("gpt-4.1", 32000, ["/responses"], adaptive: false);

    private readonly CopilotRequestContext _context = new();
    private readonly TranscodingSink _sink = new();
    private readonly List<RequestBufferLease> _leases = [];

    /// <summary>Every budgeted row with the fixture it reads.</summary>
    public static IReadOnlyDictionary<string, string> Fixtures { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["S1.request"] = "s1/request.json",
        ["S2.request"] = "s2/request.json",
        ["S3.request"] = "s3/request.json",
        ["S4.request"] = "s4/request.json",
        ["S5.request"] = "s5/request.json",
        ["S6.request"] = "s6/request.json",
        ["S7.request"] = "s7/request.json",
        ["S1.response"] = "s1/response.json",
        ["S3.response"] = "s3/response.json",
        ["S2.stream"] = "s2/response.sse",
        ["S4.stream"] = "s4/response.sse",
        ["S5.stream"] = "s5/response.sse",
        ["S6.stream"] = "s6/response.sse",
        ["S7.stream"] = "s7/response.sse",
        ["count_tokens.request"] = "s3/request.json",
        ["image.request"] = "image.request.json",
    };

    /// <summary>The stage names printed with a failure.</summary>
    public static string Describe(string row) => row switch
    {
        "S1.request" or "S2.request" => "chat validate+facts -> patch plan -> rewrite",
        "S3.request" or "S4.request" => "messages validate+facts -> patch plan -> rewrite",
        "S5.request" or "image.request" => "messages validate+facts -> decode -> chat encode",
        "S6.request" => "messages validate+facts -> decode -> responses encode -> plan -> rewrite",
        "S7.request" => "responses validate+scan -> patch plan -> rewrite",
        "S1.response" => "chat non-stream response shaping",
        "S3.response" => "messages non-stream response parse",
        "S2.stream" => "SSE frame -> chat projection -> frame write",
        "S4.stream" => "SSE frame -> messages frame write",
        "S5.stream" => "SSE frame -> chat decode -> messages stream encode",
        "S6.stream" => "SSE frame -> responses decode -> messages stream encode",
        "S7.stream" => "SSE frame -> responses frame pipeline",
        "count_tokens.request" => "messages validate -> decode -> chat encode -> token count",
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "unknown budget row"),
    };

    /// <summary>Does the setup outside the measured region and returns the stage; it returns its output length.</summary>
    public async Task<Func<int>> CreateAsync(string row, byte[] input, CancellationToken cancellationToken)
    {
        switch (row)
        {
            case "S1.response":
                return () => ShapeChatResponse(input);
            case "S3.response":
                return () => JsonRewriteParser.Parse(input, rejectDuplicateKeys: false).Success
                    ? input.Length
                    : throw Failed(row);
            case "S2.stream":
                return () => ProjectChatStream(input);
            case "S4.stream":
                return () => ForwardMessagesStream(input);
            case "S5.stream":
                return () => TranslateChatStream(input);
            case "S6.stream":
                return () => TranslateResponsesStream(input);
            case "S7.stream":
                return () => ForwardResponsesStream(input);
        }

        using var stream = new MemoryStream(input, writable: false);
        PipeReader pipe = PipeReader.Create(stream);
        RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, cancellationToken);
        await pipe.CompleteAsync();
        _leases.Add(lease);
        return row switch
        {
            "S1.request" or "S2.request" => () => PatchChat(lease),
            "S3.request" or "S4.request" => () => PatchMessages(lease),
            "S5.request" or "image.request" => () => MessagesToChat(lease),
            "S6.request" => () => MessagesToResponses(lease),
            "S7.request" => () => PatchResponses(lease),
            "count_tokens.request" => () => CountTokens(lease),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "unknown budget row"),
        };
    }

    public void Dispose()
    {
        foreach (RequestBufferLease lease in _leases)
        {
            lease.Dispose();
        }
    }

    // The pipeline validates a Chat request both strictly and for translation before it picks one.
    private int PatchChat(RequestBufferLease lease)
    {
        OpenAiChatValidationResult strict = OpenAiChatRequestValidator.Validate(lease.Memory, ContentType);
        OpenAiChatValidationResult translated = OpenAiChatRequestValidator.ValidateTranslated(lease.Memory, ContentType);
        OpenAiChatRequestFacts facts = translated.Error is null && strict.Facts is { } valid ? valid : throw Failed("chat");
        CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(
            facts, new ModelResolutionResult(facts.Model, facts.Model, model: null), _context);
        return Rewrite(lease.Memory, plan.RequestOps, facts.GenericFacts);
    }

    private int PatchMessages(RequestBufferLease lease)
    {
        AnthropicMessagesRequestFacts facts = ValidateMessages(lease);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            new ModelResolutionResult(facts.Model, facts.Model, model: null),
            Claude,
            _context,
            anthropicBetaHeader: null);
        return Rewrite(lease.Memory, plan.RequestOps, facts.GenericFacts);
    }

    private int MessagesToChat(RequestBufferLease lease)
    {
        AnthropicMessagesRequestFacts facts = ValidateMessages(lease);
        ConversationRequest decoded = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, _context);
        return CopilotChatRequestEncoder.Encode(decoded).Body.Length;
    }

    private int MessagesToResponses(RequestBufferLease lease)
    {
        AnthropicMessagesRequestFacts facts = ValidateMessages(lease);
        ConversationRequest decoded = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, _context);
        CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(decoded, Claude);
        CopilotResponsesTranslatedFacts planFacts = facts.Marker is { } marker
            ? encoded.Facts with { Marker = marker }
            : encoded.Facts;
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildTranslated(planFacts, Claude, _context);
        return Rewrite(encoded.Body, plan.RequestOps, plan.PatchFacts ?? facts.GenericFacts);
    }

    private int PatchResponses(RequestBufferLease lease)
    {
        OpenAiResponsesRequestFacts facts = OpenAiResponsesRequestValidator.Validate(
            lease.Memory, ContentType, useFunctionApplyPatch: true, inputTokensMode: false).Facts ?? throw Failed("responses");
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
            facts, new ModelResolutionResult(facts.Model, facts.Model, model: null), Gpt, _context);
        return Rewrite(lease.Memory, plan.RequestOps, facts.GenericFacts);
    }

    private int CountTokens(RequestBufferLease lease)
    {
        using JsonProbeDocument? probe = AnthropicMessagesRequestValidator.ProbeSyntax(lease.Memory, ContentType);
        AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestValidator.ValidateSchema(
            lease.Memory,
            ContentType,
            probe,
            acceptToolReference: false,
            AnthropicMessagesValidationMode.CountTokens).Facts ?? throw Failed("count_tokens");
        ConversationRequest counted = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, _context);
        var tools = new List<ConversationToolDeclaration>();
        var names = new List<string>();
        foreach (ConversationToolDeclaration declaration in counted.Tools ?? [])
        {
            tools.Add(declaration);
            if (declaration is ConversationToolDeclaration.FunctionTool function)
            {
                names.Add(function.Name.Decode());
            }
        }

        counted = counted with { Tools = [.. tools], OutputFormat = null };
        CopilotChatRequestEncoder.RequireExpressible(counted);
        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(counted, CopilotChatEncoderMode.CountTokens);
        var parameters = new TokenCountParameters(encoded.Body, counted.RequestedModel) { FunctionToolNames = [.. names] };
        return checked((int)TokenCounter.Count(parameters).TotalTokens);
    }

    private static int ShapeChatResponse(byte[] body) =>
        CopilotChatResponseShaper.TryShapeNonStream(body, out ReadOnlyMemory<byte> shaped, out _)
            ? shaped.Length
            : throw Failed("chat response");

    private int ProjectChatStream(byte[] payload)
    {
        _sink.Reset();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        using var projection = new CopilotChatStreamProjection();
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            if (frame.Data.IsEmpty)
            {
                continue;
            }

            ReadOnlyMemory<byte> data = frame.Data;
            if (!data.Span.SequenceEqual("[DONE]"u8) && !projection.TryProject(frame.Data, out data))
            {
                throw Failed("chat projection");
            }

            WriteChatFrame(null, _sink, frame, data.Span);
        }

        return _sink.Written;
    }

    private int ForwardMessagesStream(byte[] payload)
    {
        _sink.Reset();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            CopilotMessagesFrameWriter.WriteFrame(_sink, frame.Event, frame.Data);
        }

        return _sink.Written;
    }

    private int TranslateChatStream(byte[] payload)
    {
        _sink.Reset();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        using var encoder = new AnthropicMessagesStreamEncoder(_sink);
        var decoder = new CopilotChatSseDecoder();
        Action<ConversationStreamEvent> emit = item =>
        {
            ThrowOnFailure(item);
            encoder.Write(item);
        };
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            if (!decoder.DecodeFrame(frame.Data, emit))
            {
                break;
            }
        }

        decoder.Complete(emit);
        return _sink.Written;
    }

    private int TranslateResponsesStream(byte[] payload)
    {
        _sink.Reset();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        using var encoder = new AnthropicMessagesStreamEncoder(_sink);
        var decoder = new CopilotResponsesSseDecoder();
        Action<ConversationStreamEvent> emit = item =>
        {
            ThrowOnFailure(item);
            encoder.Write(item);
        };
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            if (!decoder.DecodeFrame(frame.Event, frame.Data, emit))
            {
                break;
            }
        }

        decoder.Complete(emit);
        return _sink.Written;
    }

    private int ForwardResponsesStream(byte[] payload)
    {
        _sink.Reset();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var pipeline = new ResponsesStreamFramePipeline();
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            pipeline.WriteFrame(_sink, in frame);
        }

        pipeline.Complete(clientAborted: false);
        return _sink.Written;
    }

    // A stream that fails would measure the error path instead of the translation.
    private static void ThrowOnFailure(ConversationStreamEvent item)
    {
        if (item.Kind == ConversationStreamEventKind.StreamFailed)
        {
            throw Failed("stream");
        }
    }

    private static int Rewrite(ReadOnlyMemory<byte> body, IReadOnlyList<JsonRewriteOp> ops, RequestFacts? facts)
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, body.Length + 64));
        return JsonStreamRewriter.RewriteInto(body, ops, facts, headers: null, buffer).Body.Length;
    }

    private static AnthropicMessagesRequestFacts ValidateMessages(RequestBufferLease lease) =>
        AnthropicMessagesRequestValidator.Validate(lease.Memory, ContentType).Facts ?? throw Failed("messages");

    private static InvalidOperationException Failed(string stage) => new($"the {stage} stage rejected its fixture");

    private static ModelProfile Profile(string id, int maxOutput, string[] endpoints, bool adaptive)
    {
        var model = new CopilotModel
        {
            Id = System.Text.Json.JsonElement.Parse($"\"{id}\""),
            SupportedEndpoints = [.. endpoints],
            Capabilities = new CopilotModelCapabilities
            {
                Supports = adaptive
                    ? new CopilotModelSupports { AdaptiveThinking = true, ReasoningEffort = ["low", "medium", "high"] }
                    : new CopilotModelSupports(),
                Limits = new CopilotModelLimits
                {
                    MaxOutputTokens = System.Text.Json.JsonElement.Parse(
                        maxOutput.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                },
            },
        };
        return new ModelProfile(model);
    }

    // The Chat passthrough writes each frame through a private method; measure that method itself.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "WriteFrame")]
    private static extern void WriteChatFrame(
        [UnsafeAccessorType("Ghcp.Features.CopilotChatWire.CopilotChatResponseShaper, Ghcp")] object? shaper,
        PipeWriter writer,
        SseFrame frame,
        ReadOnlySpan<byte> data);
}
