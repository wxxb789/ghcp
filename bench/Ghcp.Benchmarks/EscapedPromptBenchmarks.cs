using System.Text;
using BenchmarkDotNet.Attributes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonProbe;

namespace Ghcp.Benchmarks;

/// <summary>
/// The S3 request with its 128 KB system prompt spelled with escapes, as a real multi-line prompt is
/// (Goal 0025 N1). The fixture is derived from the S3 scenario in setup: the prompt keeps its length and
/// gains line breaks, quotes, a backslash path and non-ASCII text.
/// </summary>
[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class EscapedPromptBenchmarks : IDisposable
{
    private const string ContentType = "application/json";
    private const string Line =
        "Read the \\\"file\\\" under C:\\\\users\\\\dev before editing it; don\\u2019t guess \u00e9.\\n";

    private readonly CopilotRequestContext _context = new();
    private byte[] _body = [];
    private RequestBufferLease _lease = null!;
    private JsonProbeDocument _probe = null!;
    private AnthropicMessagesRequestFacts _facts = null!;

    [GlobalSetup]
    public async Task SetUp()
    {
        _body = await EscapePromptAsync().ConfigureAwait(false);
        using var stream = new MemoryStream(_body);
        var pipe = System.IO.Pipelines.PipeReader.Create(stream);
        _lease = await RequestBufferLease.ReadAsync(pipe).ConfigureAwait(false);
        await pipe.CompleteAsync().ConfigureAwait(false);
        _probe = AnthropicMessagesRequestValidator.ProbeSyntax(_lease.Memory, ContentType) is { Success: true } probe
            ? probe
            : throw new InvalidOperationException("The escaped S3 request does not parse.");
        _facts = AnthropicMessagesRequestValidator.Validate(_lease.Memory, ContentType).Facts
            ?? throw new InvalidOperationException("The escaped S3 request does not validate.");
        if (!_facts.HasMarker || _facts.CompactSystemPromptStart)
        {
            throw new InvalidOperationException("The escaped S3 request must keep the marker in its first message and have no compact prefix.");
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _probe?.Dispose();
        _lease?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public bool S3EscapedRequestValidate() =>
        AnthropicMessagesRequestValidator.Validate(_lease.Memory, ContentType).Error is null;

    // Schema walk plus facts (the prefix and marker probes) on a tree parsed in setup.
    [Benchmark]
    public bool S3EscapedSchemaValidate() =>
        AnthropicMessagesRequestValidator.ValidateSchema(_lease.Memory, ContentType, _probe).Error is null;

    [Benchmark]
    public ConversationRequest S3EscapedAnthropicDecode() =>
        AnthropicMessagesRequestDecoder.Decode(_lease, _facts, _facts.Model, _context);

    private static async Task<byte[]> EscapePromptAsync()
    {
        byte[] source = await File.ReadAllBytesAsync(BenchScenarios.PathOf("s3", "request.json")).ConfigureAwait(false);
        int start = source.AsSpan().IndexOf("\"text\":\"PAD"u8) + "\"text\":\"".Length;
        int length = source.AsSpan(start).IndexOf((byte)'"');
        int lineBytes = Encoding.UTF8.GetByteCount(Line);
        byte[] prompt = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Line, length / lineBytes)));
        return [.. source.AsSpan(0, start), .. prompt, .. source.AsSpan(start + length)];
    }
}
