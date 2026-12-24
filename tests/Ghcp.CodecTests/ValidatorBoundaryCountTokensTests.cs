using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;

namespace Ghcp.CodecTests;

/// <summary>
/// The 39 count-mode boundary cells: the 13-input set of 0007c applied to `max_tokens` (optional here),
/// `top_k` and `thinking.budget_tokens`, every issue list and `param` matching the count-mode zod oracle.
/// </summary>
public sealed class ValidatorBoundaryCountTokensTests
{
    private static readonly HashSet<string> NoDeltas = new(StringComparer.Ordinal);

    public static IEnumerable<string> CaseNames() => ValidatorBoundaryCases.Names("MessagesCountTokens", "boundary");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CellMatchesZodOracleInCountMode(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("MessagesCountTokens", "boundary");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            acceptToolReference: false,
            AnthropicMessagesValidationMode.CountTokens);

        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        if (meta.RootElement.GetProperty("expectedStatus").GetInt32() == 200)
        {
            await Assert.That(result.Error).IsNull().Because(caseName);
            await Assert.That(result.Facts).IsNotNull().Because(caseName);
            await Assert.That(result.Facts!.Model).IsEqualTo("m").Because(caseName);
        }

        await ValidatorBoundaryCases.AssertCellAsync(
            "MessagesCountTokens",
            "boundary",
            caseName,
            result.Error,
            AnthropicMessagesRequestValidator.CountTokensContext,
            NoDeltas,
            ct);

        if (caseName == "max-tokens-absent")
        {
            await Assert.That(result.Facts).IsNotNull().Because("count mode makes max_tokens optional");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
