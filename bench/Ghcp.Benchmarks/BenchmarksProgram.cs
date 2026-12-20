using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Running;

namespace Ghcp.Benchmarks;

/// <summary>BenchmarkDotNet entry point; forwards <c>--filter</c> and <c>--job</c> to the switcher.</summary>
public static class BenchmarksProgram
{
    public static void Main(string[] args)
    {
        ManualConfig config = ManualConfig.Create(DefaultConfig.Instance)
            .AddExporter(JsonExporter.FullCompressed);
        BenchmarkSwitcher.FromAssembly(typeof(BenchmarksProgram).Assembly).Run(args, config);
    }
}
