using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

/// <summary>Goal 0025 N1: an escaped system prompt without a marker is never materialized.</summary>
public sealed class EscapedPromptAllocationTests
{
    // Limit = min((base + branch) / 2, base x 0.95); base and branch values are in the PR body.
    [Test, Timeout(10_000)]
    public async Task ValidatingAnEscapedPromptDoesNotMaterializeIt(CancellationToken ct)
    {
        using RequestBufferLease lease = await EscapedPromptRequest.LeaseAsync(EscapedPromptRequest.Create(LargeContent()), ct);
        long bytes = Measure(() =>
            AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts!.CacheControlSanitizedCount);

        await Assert.That(bytes).IsLessThanOrEqualTo(ValidateLimit).Because($"validation allocated {bytes} B/request");
    }

    [Test, Timeout(10_000)]
    public async Task DecodingAnEscapedPromptDoesNotMaterializeIt(CancellationToken ct)
    {
        using RequestBufferLease lease = await EscapedPromptRequest.LeaseAsync(EscapedPromptRequest.Create(LargeContent()), ct);
        AnthropicMessagesRequestFacts facts =
            AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts!;
        var context = new CopilotRequestContext();
        long bytes = Measure(() =>
            AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, context).Instructions.Length);

        await Assert.That(bytes).IsLessThanOrEqualTo(DecodeLimit).Because($"decoding allocated {bytes} B/request");
    }

    private const long ValidateLimit = 250_812;

    private const long DecodeLimit = 124_413;

    private static long Measure(Func<int> run)
    {
        int sink = 0;
        for (int iteration = 0; iteration < 32; iteration++)
        {
            sink += run();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 32; iteration++)
        {
            sink += run();
        }

        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 32;
        GC.KeepAlive(sink);
        return bytes;
    }

    private static string LargeContent() =>
        string.Concat(Enumerable.Repeat("Read the \\\"file\\\" under C:\\\\users before editing.\\n", 2_600));
}
