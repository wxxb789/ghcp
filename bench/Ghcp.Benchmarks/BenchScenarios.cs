using System.IO.Pipelines;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Benchmarks;

/// <summary>The scenario fixtures copied next to the benchmark binary.</summary>
internal static class BenchScenarios
{
    public static string PathOf(string scenario, string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "scenarios", scenario, fileName);

    public static async Task<RequestBufferLease> ReadRequestAsync(string scenario)
    {
        using var stream = File.OpenRead(PathOf(scenario, "request.json"));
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
}
