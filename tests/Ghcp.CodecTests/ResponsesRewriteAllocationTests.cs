using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Allocation must-fail for Goal 0025 C3 over the S7 request stages. Each limit is
/// min((base + branch) / 2, base x 0.95) over the larger of the JIT and NativeAOT values; base and
/// branch values are in the PR body.
/// </summary>
public sealed class ResponsesRewriteAllocationTests
{
    private const long ValidateLimitBytes = 121_052;
    private const long RewriteLimitBytes = 70_304;

    [Test, NotInParallel, Timeout(10_000)]
    public async Task S7ValidationAndRewriteStayWithinTheirAllocationLimits(CancellationToken ct)
    {
        byte[] body = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "TranscodingBudget", "s7", "request.json"), ct);
        OpenAiResponsesRequestFacts facts = ResponsesRewriteRun.Validate(body).Facts!;
        CopilotResponsesPatchPlan plan = ResponsesRewriteRun.Plan(facts);

        long validate = Measure(() => ResponsesRewriteRun.Validate(body).Facts!.PhaseCount);
        long rewrite = Measure(() =>
        {
            using var buffer = new JsonRewriteBuffer(body.Length + 64);
            return JsonStreamRewriter.RewriteInto(body, plan.RequestOps, facts.GenericFacts, headers: null, buffer).Body.Length;
        });
        Console.WriteLine($"S7 validate+scan {validate} B, rewrite {rewrite} B");

        await Assert.That(validate).IsLessThanOrEqualTo(ValidateLimitBytes).Because($"validation allocated {validate} B/request");
        await Assert.That(rewrite).IsLessThanOrEqualTo(RewriteLimitBytes).Because($"the rewrite allocated {rewrite} B/request");
    }

    private static long Measure(Func<int> run)
    {
        int sink = 0;
        for (int iteration = 0; iteration < 64; iteration++)
        {
            sink += run();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 64; iteration++)
        {
            sink += run();
        }

        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 64;
        GC.KeepAlive(sink);
        return bytes;
    }
}
