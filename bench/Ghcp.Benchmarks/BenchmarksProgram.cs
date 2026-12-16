using BenchmarkDotNet.Running;

namespace Ghcp.Benchmarks;

/// <summary>BenchmarkDotNet entry point; forwards <c>--filter</c> and <c>--job</c> to the switcher.</summary>
public static class BenchmarksProgram
{
    public static void Main(string[] args) => BenchmarkSwitcher.FromAssembly(typeof(BenchmarksProgram).Assembly).Run(args);
}
