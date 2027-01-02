using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.JsonProbe;

namespace Ghcp.CodecTests;

/// <summary>
/// Goal 0025 C8a: on the S3 request the probe allocates no tree, and validation allocates little beyond the
/// facts. Each limit is min((base + branch) / 2, base x 0.95), measured against c276fac5.
/// </summary>
[NotInParallel]
public sealed class AnthropicMessagesProbeAllocationTests
{
    private const string ContentType = "application/json";
    private const int WarmUpRuns = 8;
    private const int MeasuredRuns = 4;

    // Base 200,752 B (parse) and 386,512 B (validate); branch 48 B and 6,256 B.
    private const long ParseLimitBytes = 100_400;
    private const long ValidateLimitBytes = 196_384;

    [Test, Timeout(10_000)]
    public async Task ProbingTheS3RequestStaysUnderTheAllocationLimit(CancellationToken ct)
    {
        byte[] body = await ReadS3Async(ct);
        long bytes = Allocated(() =>
        {
            using JsonProbeDocument? probe = AnthropicMessagesRequestValidator.ProbeSyntax(body, ContentType);
            return probe!.Success;
        });

        Console.WriteLine($"PROBE-ALLOCATION: bytes={bytes}");
        await Assert.That(bytes).IsLessThanOrEqualTo(ParseLimitBytes);
    }

    [Test, Timeout(10_000)]
    public async Task ValidatingTheS3RequestStaysUnderTheAllocationLimit(CancellationToken ct)
    {
        byte[] body = await ReadS3Async(ct);
        long bytes = Allocated(() => AnthropicMessagesRequestValidator.Validate(body, ContentType).Error is null);

        Console.WriteLine($"VALIDATE-ALLOCATION: bytes={bytes}");
        await Assert.That(bytes).IsLessThanOrEqualTo(ValidateLimitBytes);
    }

    private static Task<byte[]> ReadS3Async(CancellationToken ct) => File.ReadAllBytesAsync(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "TranscodingBudget", "s3", "request.json"), ct);

    // The smallest of several warmed runs: a pool refill is not the stage.
    private static long Allocated(Func<bool> stage)
    {
        bool accepted = true;
        for (int run = 0; run < WarmUpRuns; run++)
        {
            accepted &= stage();
        }

        long smallest = long.MaxValue;
        for (int run = 0; run < MeasuredRuns; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            accepted &= stage();
            smallest = Math.Min(smallest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return accepted ? smallest : throw new InvalidOperationException("The S3 request was not accepted.");
    }
}
