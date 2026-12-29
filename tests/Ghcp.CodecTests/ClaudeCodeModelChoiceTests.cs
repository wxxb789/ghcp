using System.Runtime.CompilerServices;
using System.Text.Json;
using Ghcp.Features.ClaudeCodeLaunchLine;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.CodecTests;

public sealed class ClaudeCodeModelChoiceTests
{
    private const string MainQuestion = "Select a model to use with Claude Code\n  1) alpha\n  2) beta\n> ";
    private const string SmallQuestion = "Select a small model to use with Claude Code\n  1) alpha\n  2) beta\n> ";

    [Test, Timeout(10_000)]
    public Task PickerEnabledModelsPreferred(CancellationToken ct) => AssertChoiceAsync(ct);

    [Test, Timeout(10_000)]
    public Task NoPickerEnabledModelsFallsBackToAllValidIds(CancellationToken ct) => AssertChoiceAsync(ct);

    [Test, Timeout(10_000)]
    public Task InvalidIdsAreSkippedEvenWhenPickerEnabled(CancellationToken ct) => AssertChoiceAsync(ct);

    [Test, Timeout(10_000)]
    public async Task MissingEmptyAndIdlessCatalogsHaveNoChoices(CancellationToken ct)
    {
        using JsonDocument cases = await ClaudeCodeLaunchLineTests.ReadFixtureAsync("model-choice-cases.json", ct);
        foreach (string name in new[] { "MissingCatalog", "EmptyCatalog", "IdlessCatalog" })
        {
            await AssertRowAsync(cases.RootElement, name);
        }
    }

    [Test, Timeout(10_000)]
    public async Task PromptRepromptsForOutOfRangeAndBlankThenAcceptsIndex(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var input = new StringReader("0\n3\n \n 2 \n 1 \n");
        using var output = new StringWriter { NewLine = "\n" };

        var choices = new ClaudeCodePrompt(input, output).SelectModels(["alpha", "beta"]);

        await Assert.That(choices).IsEqualTo(("beta", "alpha"));
        string failedAttempt = MainQuestion + "Invalid selection.\n";
        await Assert.That(output.ToString()).IsEqualTo(failedAttempt + failedAttempt + failedAttempt + MainQuestion + SmallQuestion);
    }

    [Test, Timeout(10_000)]
    public async Task PromptRepromptsInvalidAndCancelsOnEof(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var input = new StringReader("  beta  \nALPHA\n");
        using var output = new StringWriter { NewLine = "\n" };

        await Assert.That(() => new ClaudeCodePrompt(input, output).SelectModels(["alpha", "beta"]))
            .Throws<ClaudeCodeCancelledException>();
        await Assert.That(output.ToString()).IsEqualTo(MainQuestion + SmallQuestion + "Invalid selection.\n" + SmallQuestion);
    }

    private static async Task AssertChoiceAsync(CancellationToken ct, [CallerMemberName] string name = "")
    {
        using JsonDocument cases = await ClaudeCodeLaunchLineTests.ReadFixtureAsync("model-choice-cases.json", ct);
        await AssertRowAsync(cases.RootElement, name);
    }

    private static async Task AssertRowAsync(JsonElement cases, string name)
    {
        JsonElement row = cases.GetProperty(name);
        JsonElement models = row.GetProperty("models");
        CopilotModel[]? catalog = models.ValueKind == JsonValueKind.Null ? null : models.EnumerateArray().Select(model =>
            new CopilotModel
            {
                Id = model.TryGetProperty("id", out JsonElement id) ? id : default,
                PickerEnabled = model.TryGetProperty("model_picker_enabled", out JsonElement enabled) ? enabled : default,
            }).ToArray();
        string[] expected = row.GetProperty("expected").EnumerateArray().Select(element => element.GetString()!).ToArray();
        var actual = ClaudeCodeModelChoice.SelectableModelIds(catalog);
        await Assert.That(actual.SequenceEqual(expected, StringComparer.Ordinal)).IsTrue().Because(name);
    }
}
