using Ghcp.Features.AnthropicMessagesProtocol;

namespace Ghcp.CodecTests;

/// <summary>
/// The 39 Messages boundary cells (13 inputs x max_tokens, top_k, thinking.budget_tokens): every cell
/// matches ghc-proxy's zod issue list in count and order, including the two-issue unsafe-negative cells.
/// </summary>
public sealed class ValidatorBoundaryMessagesTests
{
    private static readonly HashSet<string> NoDeltas = new(StringComparer.Ordinal);

    public static IEnumerable<string> CaseNames() => ValidatorBoundaryCases.Names("AnthropicMessagesProtocol", "invalid/boundary");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CellMatchesZodOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("AnthropicMessagesProtocol", "invalid/boundary");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await ValidatorBoundaryCases.AssertCellAsync(
            "AnthropicMessagesProtocol",
            "invalid/boundary",
            caseName,
            result.Error,
            AnthropicMessagesRequestValidator.Context,
            NoDeltas,
            ct);
    }
}
