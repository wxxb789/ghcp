using System.Text.Json;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.EventProcessors;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace Ghcp.Benchmarks;

/// <summary>
/// BenchmarkDotNet entry point; forwards <c>--filter</c>, <c>--job</c> and <c>--artifacts</c> to the
/// switcher and turns any failed or missing benchmark report into a non-zero exit code, because
/// BenchmarkDotNet itself exits 0 when an individual benchmark fails.
/// </summary>
public static class BenchmarksProgram
{
    public static int Main(string[] args)
    {
        ManualConfig config = ManualConfig.Create(DefaultConfig.Instance)
            .AddExporter(JsonExporter.FullCompressed);
        Selection? selection = null;
        if (Environment.GetEnvironmentVariable("GHCP_BENCH_SELECTION_FILE") is string selectionPath)
        {
            selection = new Selection(selectionPath);
            config.AddEventProcessor(selection);
        }

        bool failed = false;

        foreach (Summary summary in BenchmarkSwitcher.FromAssembly(typeof(BenchmarksProgram).Assembly).Run(args, config))
        {
            if (summary.HasCriticalValidationErrors || summary.Reports.IsEmpty)
            {
                failed = true;
            }

            foreach (BenchmarkReport report in summary.Reports)
            {
                if (!report.Success || report.ResultStatistics is null)
                {
                    failed = true;
                }
            }
        }

        selection?.Write();
        return failed ? 1 : 0;
    }

    // BenchmarkDotNet has already evaluated its glob filters at this point, but a build or run
    // failure has not yet been able to drop a selected benchmark from the result summaries.
    private sealed class Selection(string path) : EventProcessor
    {
        private readonly SortedSet<string> _names = new(StringComparer.Ordinal);

        public override void OnStartBuildStage(IReadOnlyList<BuildPartition> partitions)
        {
            foreach (BuildPartition partition in partitions)
            {
                foreach (BenchmarkBuildInfo benchmark in partition.Benchmarks)
                {
                    _names.Add(FullNameProvider.GetBenchmarkName(benchmark.BenchmarkCase));
                }
            }
        }

        public void Write()
        {
            using FileStream stream = File.Create(path);
            using var writer = new Utf8JsonWriter(stream);
            writer.WriteStartArray();
            foreach (string name in _names)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
        }
    }
}
