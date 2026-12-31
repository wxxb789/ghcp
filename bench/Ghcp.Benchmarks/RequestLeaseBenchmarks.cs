using System.IO.Pipelines;
using BenchmarkDotNet.Attributes;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Benchmarks;

/// <summary>
/// The request body read of a 200 KB body (Goal 0025). The body arrives in the pipe reader's default
/// 4 KB segments, so the lease grows as it does for a body that is not yet fully buffered.
/// </summary>
[JsonExporterAttribute.Full]
[MemoryDiagnoser]
public class RequestLeaseBenchmarks : IDisposable
{
    private MemoryStream _body = null!;

    [GlobalSetup]
    public void SetUp() => _body = new MemoryStream(File.ReadAllBytes(BenchScenarios.PathOf("s3", "request.json")), writable: false);

    [GlobalCleanup]
    public void Dispose()
    {
        _body?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public async Task<int> RequestLeaseRead200KB()
    {
        _body.Position = 0;
        PipeReader pipe = PipeReader.Create(_body, new StreamPipeReaderOptions(leaveOpen: true));
        using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe).ConfigureAwait(false);
        await pipe.CompleteAsync().ConfigureAwait(false);
        return lease.Memory.Length;
    }
}
