using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadTraceTests
{
    private static JsonElement Case(string name)
    {
        string path = Path.Combine(
            FixtureJson.FixtureDirectory("GenerativePipeline"),
            "CrossWireFallback",
            "trace-cases.json");
        using JsonDocument document = FixtureJson.ReadDocument(path);
        return document.RootElement.Clone().GetProperty("cases").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == name);
    }

    private static ModelTraceTag Tag(string tagText) => tagText switch
    {
        "CONFIG_REWRITE" => ModelTraceTag.ConfigRewrite,
        "AUTO_CORRECT" => ModelTraceTag.AutoCorrect,
        "MODEL_RESOLVE" => ModelTraceTag.ModelResolve,
        "COMPACT" => ModelTraceTag.Compact,
        "OVERLOAD_FALLBACK" => ModelTraceTag.OverloadFallback,
        _ => throw new InvalidOperationException($"Unknown trace tag {tagText}"),
    };

    private static ModelTraceStep[] Steps(JsonElement array) =>
        array.EnumerateArray()
            .Select(static step => new ModelTraceStep(
                Tag(step.GetProperty("tag").GetString()!),
                step.GetProperty("from").GetString()!,
                step.GetProperty("to").GetString()!))
            .ToArray();

    private static ModelTraceStep[] Expected(JsonElement array) =>
        array.EnumerateArray()
            .Select(static step => new ModelTraceStep(
                Tag(step.GetProperty("tag").GetString()!),
                step.GetProperty("from").GetString()!,
                step.GetProperty("to").GetString()!))
            .ToArray();

    private static (string Tag, string From, string To) Shape(ModelTraceStep step) =>
        (step.TagText, step.From, step.To);

    [Test, Timeout(10_000)]
    public async Task SourceTracePreservedAndOverloadStepAppended(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        JsonElement fixture = Case("rewrite-and-family-source-steps");
        ModelTraceStep[] sourceTrace = Steps(fixture.GetProperty("sourceTrace"));
        ModelTraceStep[] expected = Expected(fixture.GetProperty("expected"));
        IReadOnlyList<ModelTraceStep> actual = GenerativePipelineRunner.ComposeFallbackTrace(
            fixture.GetProperty("sourceModel").GetString()!,
            fixture.GetProperty("targetModel").GetString()!,
            sourceTrace);
        await Assert.That(actual.Select(Shape).SequenceEqual(expected.Select(Shape))).IsTrue()
            .Because(string.Join(", ", actual.Select(Shape)));
        await Assert.That(actual.Count).IsEqualTo(sourceTrace.Length + 1);
        await Assert.That(actual.Count).IsEqualTo(3);
        await Assert.That(actual[^1].TagText).IsEqualTo("OVERLOAD_FALLBACK");
        await Assert.That(actual[^1].From).IsEqualTo("claude-opus-5.5");
        await Assert.That(actual[^1].To).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(actual.Take(sourceTrace.Length).Select(Shape).SequenceEqual(sourceTrace.Select(Shape))).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EmptySourceTraceYieldsSingleOverloadStep(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        JsonElement fixture = Case("empty-source-trace");
        ModelTraceStep[] sourceTrace = Steps(fixture.GetProperty("sourceTrace"));
        ModelTraceStep[] expected = Expected(fixture.GetProperty("expected"));
        IReadOnlyList<ModelTraceStep> actual = GenerativePipelineRunner.ComposeFallbackTrace(
            fixture.GetProperty("sourceModel").GetString()!,
            fixture.GetProperty("targetModel").GetString()!,
            sourceTrace);
        await Assert.That(sourceTrace.Length).IsEqualTo(0);
        await Assert.That(actual.Count).IsEqualTo(1);
        await Assert.That(actual.Select(Shape).SequenceEqual(expected.Select(Shape))).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task OverloadTagTextIsOverloadFallback(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(new ModelTraceStep(ModelTraceTag.OverloadFallback, "source", "target").TagText)
            .IsEqualTo("OVERLOAD_FALLBACK");
        IReadOnlyList<ModelTraceStep> trace = GenerativePipelineRunner.ComposeFallbackTrace("source", "target", []);
        await Assert.That(trace.Count).IsEqualTo(1);
        await Assert.That(trace[0].TagText).IsEqualTo("OVERLOAD_FALLBACK");
    }
}
