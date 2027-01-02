using BenchmarkDotNet.Attributes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonProbe;

namespace Ghcp.Benchmarks;

/// <summary>
/// The two halves of <c>S3RequestValidate</c> (Goal 0025): the syntax parse alone, and the schema
/// walk plus facts on a document probed once in setup.
/// </summary>
[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class MessagesValidationBenchmarks : IDisposable
{
    private const string ContentType = "application/json";

    private RequestBufferLease _lease = null!;
    private JsonProbeDocument _probe = null!;

    [GlobalSetup]
    public async Task SetUp()
    {
        _lease = await BenchScenarios.ReadRequestAsync("s3").ConfigureAwait(false);
        _probe = AnthropicMessagesRequestValidator.ProbeSyntax(_lease.Memory, ContentType) is { Success: true } probe
            ? probe
            : throw new InvalidOperationException("The S3 fixture does not parse.");

        if (!S3SchemaValidate())
        {
            throw new InvalidOperationException("The S3 fixture does not validate.");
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
    public bool S3RequestParse()
    {
        using JsonProbeDocument? probe = AnthropicMessagesRequestValidator.ProbeSyntax(_lease.Memory, ContentType);
        return probe!.Success;
    }

    [Benchmark]
    public bool S3SchemaValidate() =>
        AnthropicMessagesRequestValidator.ValidateSchema(_lease.Memory, ContentType, _probe).Error is null;
}
