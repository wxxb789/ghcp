using Ghcp.Features.OpenAiResponsesProtocol;

namespace Ghcp.CodecTests;

/// <summary>
/// The 39 Responses boundary cells (13 inputs x max_output_tokens, max_tool_calls,
/// context_management[0].compact_threshold). The nested field must carry its full parent path.
/// </summary>
public sealed class ValidatorBoundaryResponsesTests
{
    private static readonly HashSet<string> NoDeltas = new(StringComparer.Ordinal);

    public static IEnumerable<string> CaseNames() => ValidatorBoundaryCases.Names("ValidatorBoundaries/responses", "");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CellMatchesZodOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("ValidatorBoundaries", "responses");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(body, "application/json", false);
        await ValidatorBoundaryCases.AssertCellAsync(
            "ValidatorBoundaries",
            "responses",
            caseName,
            result.Error,
            OpenAiResponsesRequestValidator.CreateContext,
            NoDeltas,
            ct);
    }
}
