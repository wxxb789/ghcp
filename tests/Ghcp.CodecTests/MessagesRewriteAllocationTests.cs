using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Allocation must-fail for Goal 0025 C7: the S3 request rewrite. Base (ddec11e0) and branch values are
/// 57,216 and 12,272 B per request under JIT and NativeAOT; the limit is min((base + branch) / 2, base x 0.95).
/// </summary>
public sealed class MessagesRewriteAllocationTests
{
    private const long LimitBytes = 34_744;

    [Test, NotInParallel, Timeout(30_000)]
    public async Task S3RequestRewriteStaysWithinItsAllocationLimit(CancellationToken ct)
    {
        string path = Path.Combine(RepositoryRoot(), "bench", "scenarios", "s3", "request.json");
        MessagesRewriteRun run = MessagesRewriteRun.Prepare(await File.ReadAllBytesAsync(path, ct));
        int sink = 0;

        void Rewrite()
        {
            using var buffer = new JsonRewriteBuffer(run.Body.Length + 64);
            sink += JsonStreamRewriter.RewriteInto(run.Body, run.Plan.RequestOps, run.Facts, headers: null, buffer).Body.Length;
        }

        for (int iteration = 0; iteration < 64; iteration++)
        {
            Rewrite();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 64; iteration++)
        {
            Rewrite();
        }

        long bytesPerRequest = (GC.GetAllocatedBytesForCurrentThread() - before) / 64;
        await Assert.That(bytesPerRequest).IsLessThanOrEqualTo(LimitBytes)
            .Because($"the S3 request rewrite allocated {bytesPerRequest} B/request");
        await Assert.That(sink).IsGreaterThan(0);
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
