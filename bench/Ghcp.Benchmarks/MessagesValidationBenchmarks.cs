using BenchmarkDotNet.Attributes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Benchmarks;

/// <summary>
/// The two halves of <c>S3RequestValidate</c> (Goal 0025): the syntax parse alone, and the schema
/// walk plus facts on a tree parsed once in setup.
/// </summary>
[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class MessagesValidationBenchmarks : IDisposable
{
    private const string ContentType = "application/json";

    private RequestBufferLease _lease = null!;
    private JsonRewriteParseResult _parsed = null!;

    [GlobalSetup]
    public async Task SetUp()
    {
        _lease = await BenchScenarios.ReadRequestAsync("s3").ConfigureAwait(false);
        _parsed = AnthropicMessagesRequestValidator.ParseSyntax(_lease.Memory, ContentType) is { Success: true } parsed
            ? parsed
            : throw new InvalidOperationException("The S3 fixture does not parse.");

        List<object?> before = BenchTreeSnapshot.Capture(_parsed.Root!);
        if (!S3SchemaValidate())
        {
            throw new InvalidOperationException("The S3 fixture does not validate.");
        }

        if (!before.SequenceEqual(BenchTreeSnapshot.Capture(_parsed.Root!)))
        {
            throw new InvalidOperationException("Validation changed the parsed tree; this row must parse per operation.");
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _lease?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public JsonRewriteParseResult? S3RequestParse() =>
        AnthropicMessagesRequestValidator.ParseSyntax(_lease.Memory, ContentType);

    [Benchmark]
    public bool S3SchemaValidate() =>
        AnthropicMessagesRequestValidator.ValidateSchema(_lease.Memory, ContentType, _parsed).Error is null;
}
