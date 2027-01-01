using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Goal 0025 TG: a committed allocation budget for the hot-path stages of S1-S7, count_tokens and one
/// image request. Each row checks the bytes one run allocates on the fixture, and the slope
/// <c>(alloc_large - alloc_small) / added_input_bytes</c> against the grown, escaped variant: a byte
/// path stays near 0 or 1, one decode to a string adds about 2. Budgets may only go down.
/// </summary>
[NotInParallel]
public sealed class TranscodingBudgetTests
{
    private const int WarmUpRuns = 8;
    private const int MeasuredRuns = 4;

    /// <summary>Set to a file path to append each row's measurement, for recording a new budget.</summary>
    private const string ReportVariable = "GHCP_TRANSCODING_BUDGET_REPORT";

    [Test, Timeout(10_000)]
    [Arguments("S1.request")]
    [Arguments("S2.request")]
    [Arguments("S3.request")]
    [Arguments("S4.request")]
    [Arguments("S5.request")]
    [Arguments("S6.request")]
    [Arguments("S7.request")]
    [Arguments("S1.response")]
    [Arguments("S3.response")]
    [Arguments("S2.stream")]
    [Arguments("S4.stream")]
    [Arguments("S5.stream")]
    [Arguments("S6.stream")]
    [Arguments("S7.stream")]
    [Arguments("count_tokens.request")]
    [Arguments("image.request")]
    public async Task StageStaysWithinItsAllocationBudget(string row, CancellationToken ct)
    {
        TranscodingSample sample = await MeasureAsync(row, plant: null, ct);
        await ReportAsync(row, sample, ct);

        IReadOnlyList<string> violations = await EvaluateAsync(row, sample, ct);

        // Assert.Fail prints the whole message; an equality assertion would truncate the numbers.
        if (violations.Count > 0)
        {
            Assert.Fail(string.Join(Environment.NewLine, violations));
        }
    }

    [Test, Timeout(10_000)]
    public async Task EveryBudgetRowIsMeasuredAndEveryMeasuredRowHasABudget(CancellationToken ct)
    {
        using JsonDocument budgets = await ReadBudgetsAsync(ct);

        string[] committed = [.. budgets.RootElement.EnumerateObject().Select(row => row.Name).Order(StringComparer.Ordinal)];

        await Assert.That(string.Join(',', committed))
            .IsEqualTo(string.Join(',', TranscodingStages.Fixtures.Keys.Order(StringComparer.Ordinal)));
    }

    /// <summary>The must-fail: one needless decode of the request text breaks both assertions.</summary>
    [Test, Timeout(10_000)]
    public async Task PlantedDecodeInTheS3StageFailsTheGuard(CancellationToken ct)
    {
        TranscodingSample sample = await MeasureAsync(
            "S3.request",
            static (stage, text) => () => Encoding.UTF8.GetString(text).Length + stage(),
            ct);

        IReadOnlyList<string> violations = await EvaluateAsync("S3.request", sample, ct);

        await Assert.That(violations).Count().IsEqualTo(2);
        await Assert.That(violations[0]).Contains("allocated bytes");
        await Assert.That(violations[1]).Contains("slope");
    }

    private static async Task<TranscodingSample> MeasureAsync(
        string row,
        Func<Func<int>, byte[], Func<int>>? plant,
        CancellationToken ct)
    {
        string fixture = TranscodingStages.Fixtures[row];
        byte[] small = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "TranscodingBudget", fixture), ct);
        byte[] large = row.EndsWith(".stream", StringComparison.Ordinal)
            ? TranscodingPayloads.GrowSse(small)
            : TranscodingPayloads.GrowJson(small);
        using var stages = new TranscodingStages();
        Func<int> smallStage = await stages.CreateAsync(row, small, ct);
        Func<int> largeStage = await stages.CreateAsync(row, large, ct);
        if (plant is not null)
        {
            smallStage = plant(smallStage, small);
            largeStage = plant(largeStage, large);
        }

        return new TranscodingSample(Allocated(smallStage), Allocated(largeStage), large.Length - small.Length);
    }

    // The smallest of several warmed runs: a pool refill or a one-off cache growth is not the stage.
    private static long Allocated(Func<int> stage)
    {
        long sink = 0;
        for (int run = 0; run < WarmUpRuns; run++)
        {
            sink += stage();
        }

        long smallest = long.MaxValue;
        for (int run = 0; run < MeasuredRuns; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sink += stage();
            smallest = Math.Min(smallest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return sink > 0 ? smallest : throw new InvalidOperationException("the stage produced no output");
    }

    private static async Task<IReadOnlyList<string>> EvaluateAsync(string row, TranscodingSample sample, CancellationToken ct)
    {
        using JsonDocument budgets = await ReadBudgetsAsync(ct);
        JsonElement budget = budgets.RootElement.GetProperty(row);
        long bytes = budget.GetProperty("bytes").GetInt64();
        double k = budget.GetProperty("k").GetDouble();
        string where = $"scenario {row}, stage [{TranscodingStages.Describe(row)}]";
        var violations = new List<string>();
        if (sample.SmallBytes > bytes)
        {
            violations.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{where}: allocated bytes {sample.SmallBytes} exceed the budget {bytes} (slope {sample.Slope:F3})"));
        }

        if (sample.AddedInputBytes <= 0 || sample.Slope > k)
        {
            violations.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{where}: slope {sample.Slope:F3} exceeds k {k} ({sample.SmallBytes} -> {sample.LargeBytes} B over +{sample.AddedInputBytes} input B)"));
        }

        return violations;
    }

    private static async Task<JsonDocument> ReadBudgetsAsync(CancellationToken ct) => JsonDocument.Parse(
        await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "TranscodingBudget", "budgets.json"), ct));

    private static async Task ReportAsync(string row, TranscodingSample sample, CancellationToken ct)
    {
        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"{row} {sample.SmallBytes} {sample.LargeBytes} {sample.AddedInputBytes} {sample.Slope:F4}{Environment.NewLine}");
        if (Environment.GetEnvironmentVariable(ReportVariable) is { Length: > 0 } path)
        {
            await File.AppendAllTextAsync(path, line, ct);
        }
    }
}
