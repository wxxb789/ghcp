using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// The rewritten Messages request body and header map are byte-identical to what the pre-Goal-0025-C7
/// head (ddec11e0) produced. Large bodies are recorded as length and SHA-256.
/// </summary>
public sealed class MessagesRewriteBytesTests
{
    [Test, Timeout(10_000)]
    public async Task RewrittenRequestsMatchTheBaseHeadBytes(CancellationToken ct)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CopilotMessagesWire", "rewrite-bytes", "base-ddec11e0.json");
        using JsonDocument expected = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        int count = 0;
        foreach ((string name, byte[] body) in MessagesRewriteByteCases.All(RepositoryRoot()))
        {
            MessagesRewriteRun run = MessagesRewriteRun.Prepare(body);
            using var buffer = new JsonRewriteBuffer(body.Length + 64);
            JsonRewriteResult result = JsonStreamRewriter.RewriteInto(
                run.Body, run.Plan.RequestOps, run.Facts, run.Plan.Headers, buffer);
            JsonElement entry = expected.RootElement.GetProperty(name);

            await Assert.That(MessagesRewriteRun.Describe(result.Body.Span)).IsEqualTo(entry.GetProperty("body").GetString()).Because(name);
            await Assert.That(MessagesRewriteRun.Describe(result.Headers!)).IsEqualTo(entry.GetProperty("headers").GetString()).Because(name);
            count++;
        }

        await Assert.That(count).IsEqualTo(expected.RootElement.EnumerateObject().Count());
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
