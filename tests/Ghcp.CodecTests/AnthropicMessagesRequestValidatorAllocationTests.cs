using System.Text;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>Goal 0025 C1: the schema walk of a valid request allocates little beyond its facts.</summary>
public sealed class AnthropicMessagesRequestValidatorAllocationTests
{
    private const int Turns = 16;
    private const int Iterations = 64;
    private const long LimitBytes = 323_316;

    [Test, Timeout(10_000)]
    public async Task ValidMultiTurnRequestStaysUnderTheAllocationLimit(CancellationToken ct)
    {
        byte[] body = Request();
        JsonRewriteParseResult parsed = AnthropicMessagesRequestValidator.ParseSyntax(body, "application/json")!;
        int failures = Run(body, parsed);
        long before = GC.GetAllocatedBytesForCurrentThread();
        failures += Run(body, parsed);
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / Iterations;

        Console.WriteLine($"VALIDATOR-ALLOCATION: bytes={bytes}");
        await Assert.That(failures).IsEqualTo(0);
        await Assert.That(bytes).IsLessThanOrEqualTo(LimitBytes);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static int Run(byte[] body, JsonRewriteParseResult parsed)
    {
        int failures = 0;
        for (int index = 0; index < Iterations; index++)
        {
            failures += AnthropicMessagesRequestValidator.ValidateSchema(body, "application/json", parsed).Error is null ? 0 : 1;
        }

        return failures;
    }

    private static byte[] Request()
    {
        string text = string.Concat(Enumerable.Repeat("line\\n", 200));
        var messages = new StringBuilder($$"""{"role":"user","content":"{{text}}"}""");
        for (int turn = 0; turn < Turns; turn++)
        {
            messages.Append($$$"""
                ,{"role":"assistant","content":[{"type":"thinking","thinking":"{{{text}}}","signature":"sig"},{"type":"text","text":"{{{text}}}"},{"type":"tool_use","id":"call{{{turn}}}","name":"read","input":{"path":"a"}}]}
                ,{"role":"user","content":[{"type":"tool_result","tool_use_id":"call{{{turn}}}","content":[{"type":"text","text":"{{{text}}}"}],"is_error":false}]}
                """);
        }

        return Encoding.UTF8.GetBytes($$$$"""
            {"model":"claude-opus-5.5","max_tokens":16,"thinking":{"type":"enabled","budget_tokens":1024},"tools":[{"name":"read","description":"d","input_schema":{"type":"object"}}],"tool_choice":{"type":"tool","name":"read"},"system":"{{{{text}}}}","messages":[{{{{messages}}}}]}
            """);
    }
}
