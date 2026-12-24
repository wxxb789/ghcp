using Ghcp.Features.OpenAiChatProtocol;

namespace Ghcp.CodecTests;

/// <summary>
/// The 65 Chat boundary cells (13 inputs x max_tokens, max_completion_tokens, n, seed, thinking_budget).
/// `max_completion_tokens` is the declared `chat-validation-current-fields` delta: ghc-proxy accepts it
/// unvalidated, ghcp validates it, and each cell records that as a delta patch over the oracle.
/// </summary>
public sealed class ValidatorBoundaryChatTests
{
    public static IEnumerable<string> CaseNames() => ValidatorBoundaryCases.Names("OpenAiChatProtocol", "invalid/boundary");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CellMatchesZodOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("OpenAiChatProtocol", "invalid/boundary");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(body, "application/json");
        await ValidatorBoundaryCases.AssertCellAsync(
            "OpenAiChatProtocol",
            "invalid/boundary",
            caseName,
            result.Error,
            OpenAiChatRequestValidator.Context,
            DeltaIds.ChatValidator,
            ct);
    }
}
