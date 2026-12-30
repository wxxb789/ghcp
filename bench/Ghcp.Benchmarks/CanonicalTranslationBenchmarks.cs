using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Sse;
using static Ghcp.Kernel.Conversation.ConversationStreamEvent;

namespace Ghcp.Benchmarks;

[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class CanonicalTranslationBenchmarks : IDisposable
{
    private const string ChatModel = "claude-sonnet-5";

    private readonly CopilotRequestContext _context = new();
    private readonly ArrayBufferWriter<byte> _streamOutput = new();
    private RequestBufferLease _s3Lease = null!;
    private RequestBufferLease _s5Lease = null!;
    private AnthropicMessagesRequestFacts _s3Facts = null!;
    private ConversationRequest _s3Request = null!;
    private ConversationRequest _s3MultilineRequest = null!;
    private ConversationRequest _s5Request = null!;
    private CopilotResponsesTranslatedFacts _s6Facts = null!;
    private CopilotResponsesPatchPlan _s6Plan = null!;
    private ReadOnlyMemory<byte> _s6Encoded;
    private ReadOnlyMemory<byte>[] _frames = [];
    private ConversationStreamEvent[] _events = [];
    private Action<ConversationStreamEvent> _countEvent = null!;
    private int _eventCount;

    [GlobalSetup]
    public async Task SetUp()
    {
        _s3Lease = await ReadRequestAsync("s3").ConfigureAwait(false);
        _s5Lease = await ReadRequestAsync("s5").ConfigureAwait(false);
        _s3Facts = Validate(_s3Lease);
        _s3Request = AnthropicMessagesRequestDecoder.Decode(_s3Lease, _s3Facts, _s3Facts.Model, _context);
        _s3MultilineRequest = WithMultiLineSystemPrompt(_s3Request);
        _s5Request = AnthropicMessagesRequestDecoder.Decode(_s5Lease, Validate(_s5Lease), ChatModel, _context);
        CopilotResponsesEncodedRequest s6Encoded = CopilotResponsesRequestEncoder.Encode(_s3Request, BenchModels.Claude());
        _s6Encoded = s6Encoded.Body;
        _s6Facts = s6Encoded.Facts;
        _s6Plan = CopilotResponsesPatchPlan.BuildTranslated(_s6Facts, BenchModels.Claude(), _context);
        _frames = ParseFrames(File.ReadAllBytes(ScenarioPath("s5", "response.sse")));

        List<ConversationStreamEvent> events = [];
        DecodeStream(item => events.Add(OwnEvent(item)));
        _events = [.. events];
        _countEvent = CountEvent;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        _s5Lease?.Dispose();
        _s3Lease?.Dispose();
    }

    [Benchmark]
    public ConversationRequest AnthropicDecode() =>
        AnthropicMessagesRequestDecoder.Decode(_s3Lease, _s3Facts, _s3Facts.Model, _context);

    [Benchmark]
    public bool S3RequestValidate() =>
        AnthropicMessagesRequestValidator.Validate(_s3Lease.Memory, "application/json").Error is null;

    [Benchmark]
    public int S6RequestTranslate()
    {
        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(_s3Lease, _s3Facts, _s3Facts.Model, _context);
        return CopilotResponsesRequestEncoder.Encode(request, BenchModels.Claude()).Body.Length;
    }

    [Benchmark]
    public int S6RequestEncodeOnly() =>
        CopilotResponsesRequestEncoder.Encode(_s3Request, BenchModels.Claude()).Body.Length;

    // The same request with a realistic multi-line system prompt: every 80th pair of characters is a
    // line break, so its token carries \n escapes (which the JS escaper spells the same way).
    [Benchmark]
    public int S6RequestEncodeOnlyMultiline() =>
        CopilotResponsesRequestEncoder.Encode(_s3MultilineRequest, BenchModels.Claude()).Body.Length;

    [Benchmark]
    public int S6RequestPlan() =>
        CopilotResponsesPatchPlan.BuildTranslated(_s6Facts, BenchModels.Claude(), _context).RequestOps.Count;

    // The translated cell's second pass: the plan's ops over the body the encoder just built.
    [Benchmark]
    public int S6RequestRewrite()
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, _s6Encoded.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            _s6Encoded,
            _s6Plan.RequestOps,
            _s3Facts.GenericFacts,
            headers: null,
            buffer);
        return rewritten.Body.Length;
    }

    // Everything the S6 request side does per request outside Kestrel and the upstream send.
    [Benchmark]
    public int S6RequestPipeline()
    {
        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(_s3Lease, _s3Facts, _s3Facts.Model, _context);
        CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, BenchModels.Claude());
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildTranslated(
            encoded.Facts,
            BenchModels.Claude(),
            _context);
        using var buffer = new JsonRewriteBuffer(Math.Max(256, encoded.Body.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            encoded.Body,
            plan.RequestOps,
            _s3Facts.GenericFacts,
            headers: null,
            buffer);
        return rewritten.Body.Length;
    }

    [Benchmark]
    public ReadOnlyMemory<byte> ChatEncode() => CopilotChatRequestEncoder.Encode(_s5Request).Body;

    [Benchmark]
    public int ChatSseDecode()
    {
        _eventCount = 0;
        DecodeStream(_countEvent);
        return _eventCount;
    }

    [Benchmark]
    public int AnthropicStreamEncode()
    {
        _streamOutput.ResetWrittenCount();
        using var encoder = new AnthropicMessagesStreamEncoder(_streamOutput);
        foreach (ConversationStreamEvent item in _events)
        {
            encoder.Write(item);
        }

        return _streamOutput.WrittenCount;
    }

    private void CountEvent(ConversationStreamEvent _) => _eventCount++;

    // Benchmark the encoders separately. Snapshot borrowed values in setup, preserving the
    // quoted JSON token so encoding still takes the raw-token path used in the live translator.
    private static ConversationStreamEvent OwnEvent(ConversationStreamEvent item) => item.Kind switch
    {
        ConversationStreamEventKind.ResponseStarted => new ResponseStartedEvent(
            OwnText(item.Id.GetValueOrDefault()), OwnText(item.Model.GetValueOrDefault()), item.Usage),
        ConversationStreamEventKind.PartStarted => new PartStartedEvent(
            item.Index, item.PartKind, OwnOptionalText(item.CallId), OwnOptionalText(item.Name)),
        ConversationStreamEventKind.TextDelta => new TextDeltaEvent(item.Index, OwnText(item.Text)),
        ConversationStreamEventKind.ReasoningDelta => new ReasoningDeltaEvent(item.Index, OwnText(item.Text)),
        ConversationStreamEventKind.ToolArgumentsDelta => new ToolArgumentsDeltaEvent(item.Index, OwnText(item.Text)),
        ConversationStreamEventKind.CitationAdded => new CitationAddedEvent(
            item.Index, ConversationJson.FromOwned(item.Raw.Memory.ToArray())),
        ConversationStreamEventKind.ResponseCompleted => new ResponseCompletedEvent(
            item.StopReason, item.Usage, OwnOptionalText(item.StopSequence)),
        _ => item,
    };

    private static ConversationText? OwnOptionalText(ConversationText? text) =>
        text is { } value ? OwnText(value) : null;

    private static ConversationText OwnText(ConversationText text)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            text.WriteTo(writer);
            writer.Flush();
        }

        ConversationJson json = ConversationJson.FromOwned(buffer.WrittenMemory);
        var reader = new Utf8JsonReader(json.Span);
        reader.Read();
        return ConversationText.FromToken(json, ref reader);
    }

    private static ConversationText OwnString(string value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsJsonWriter.WriteString(writer, value);
            writer.Flush();
        }

        ConversationJson json = ConversationJson.FromOwned(buffer.WrittenMemory);
        var reader = new Utf8JsonReader(json.Span);
        reader.Read();
        return ConversationText.FromToken(json, ref reader);
    }

    private static ConversationRequest WithMultiLineSystemPrompt(ConversationRequest request)
    {
        var instructions = new ConversationPart[request.Instructions.Length];
        for (int index = 0; index < instructions.Length; index++)
        {
            if (request.Instructions[index] is not ConversationPart.TextPart block)
            {
                instructions[index] = request.Instructions[index];
                continue;
            }

            string text = block.Text.Decode();
            var lines = new System.Text.StringBuilder(text.Length + (text.Length / 40));
            for (int start = 0; start < text.Length; start += 80)
            {
                int end = Math.Min(start + 80, text.Length);
                int keep = Math.Max(start, end - 2);
                lines.Append(text, start, keep - start);
                if (keep < end)
                {
                    lines.Append('\n');
                }
            }

            instructions[index] = block with { Text = OwnString(lines.ToString()) };
        }

        return request with { Instructions = instructions };
    }

    private void DecodeStream(Action<ConversationStreamEvent> emit)
    {
        var decoder = new CopilotChatSseDecoder();
        foreach (ReadOnlyMemory<byte> frame in _frames)
        {
            if (!decoder.DecodeFrame(frame, emit))
            {
                break;
            }
        }

        decoder.Complete(emit);
    }

    private static async Task<RequestBufferLease> ReadRequestAsync(string scenario)
    {
        using var stream = File.OpenRead(ScenarioPath(scenario, "request.json"));
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            return await RequestBufferLease.ReadAsync(pipe).ConfigureAwait(false);
        }
        finally
        {
            await pipe.CompleteAsync().ConfigureAwait(false);
        }
    }

    private static AnthropicMessagesRequestFacts Validate(RequestBufferLease lease)
    {
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json");
        return result.Facts ?? throw new InvalidOperationException($"Invalid benchmark request: {result.Error?.Message}");
    }

    private static ReadOnlyMemory<byte>[] ParseFrames(byte[] payload)
    {
        SequenceReader<byte> input = new(new ReadOnlySequence<byte>(payload));
        using SseFrameReader reader = new(SseFieldRule.FetchEventStream);
        List<ReadOnlyMemory<byte>> frames = [];
        while (reader.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            frames.Add(frame.Data.ToArray());
        }

        return [.. frames];
    }

    private static string ScenarioPath(string scenario, string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "scenarios", scenario, fileName);
}
