using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TUnit.Core;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardM365PanelMatrixCoverageTests
{
    [Test]
    public async Task EveryScopeCitesKnownTestsSuitesMutationsAndScreenshots(CancellationToken ct)
    {
        using JsonDocument coverage = await DashboardM365PanelEvidence.ReadAsync(DashboardM365PanelEvidence.EvidencePath("scope-coverage.json"), ct);
        using JsonDocument suites = await DashboardM365PanelEvidence.ReadAsync(DashboardM365PanelEvidence.EvidencePath("ui-counts.json"), ct);
        using JsonDocument plan = await DashboardM365PanelEvidence.ReadAsync(DashboardM365PanelEvidence.EvidencePath("probes", "mutation-plan.json"), ct);
        using JsonDocument cases = await DashboardM365PanelEvidence.ReadAsync(DashboardM365PanelEvidence.FixturePath("e2e-cases.json"), ct);

        JsonElement matrix = coverage.RootElement;
        await Assert.That(matrix.GetProperty("schema").GetInt32()).IsEqualTo(1);
        await AssertSetAsync(matrix.GetProperty("scopes").EnumerateArray().Select(row => row.GetProperty("scope").GetString()!),
            ["m365-panel", "panel-data-loading", "broker-contract-seam", "e2e-evidence"], "scope names");
        await AssertSetAsync(Strings(matrix.GetProperty("parityTags")),
            ["m365-in-process", "m365-dashboard-fields", "dashboard-ui-e2e-harness"], "parity activation tags");

        string[] codec =
        [
            TestClass(typeof(DashboardM365PanelThresholdsTests)),
            TestClass(typeof(DashboardM365PanelMutationPlanTests)),
            TestClass(typeof(DashboardM365PanelProvenanceTests)),
            TestClass(typeof(DashboardM365PanelMatrixCoverageTests)),
        ];
        string[] suiteNames = [.. suites.RootElement.EnumerateArray().Select(row => row.GetProperty("suite").GetString()!)];
        string[] mutationIds = [.. plan.RootElement.GetProperty("entries").EnumerateArray().Select(row => row.GetProperty("id").GetString()!)];
        string[] screenshots = [.. cases.RootElement.GetProperty("screenshots").EnumerateArray().Select(row => row.GetString()!)];
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement row in matrix.GetProperty("scopes").EnumerateArray())
        {
            string scope = row.GetProperty("scope").GetString()!;
            string[] tests = [.. Strings(row.GetProperty("tests"))];
            string[] vitest = [.. Strings(row.GetProperty("vitest"))];
            await Assert.That(tests.Length + vitest.Length).IsGreaterThan(0).Because(scope);
            foreach (string name in tests)
                await Assert.That(codec.Contains(name, StringComparer.Ordinal)).IsTrue().Because(name);
            foreach (string suite in vitest)
                await Assert.That(suiteNames.Contains(suite, StringComparer.Ordinal)).IsTrue().Because(suite);
            foreach (string id in Strings(row.GetProperty("mutations")))
                await Assert.That(mutationIds.Contains(id, StringComparer.Ordinal)).IsTrue().Because(id);
            foreach (string shot in Strings(row.GetProperty("screenshots")))
            {
                await Assert.That(screenshots.Contains(shot, StringComparer.Ordinal)).IsTrue().Because(shot);
                seen.Add(shot);
            }
        }

        await AssertSetAsync(matrix.GetProperty("scopes").EnumerateArray().SelectMany(row => Strings(row.GetProperty("vitest"))),
            suiteNames, "Vitest suite coverage");
        await AssertSetAsync(matrix.GetProperty("scopes").EnumerateArray().SelectMany(row => Strings(row.GetProperty("mutations"))),
            mutationIds, "mutation coverage");
        await AssertSetAsync(seen, screenshots, "screenshot coverage");

        // The goal's scope table names the same four surfaces and cites only existing Codec classes.
        string[] goal = await File.ReadAllLinesAsync(Path.Combine(
            DashboardM365PanelEvidence.Root(), DashboardM365PanelEvidence.GoalFile), ct);
        string[] rows = [.. goal.SkipWhile(static line => line != "#### Scope coverage surfaces").Skip(1)
            .TakeWhile(static line => !line.StartsWith('#'))
            .Where(static line => line.StartsWith('|')).Skip(2)];
        await Assert.That(rows.Length).IsEqualTo(4);
        foreach (string row in rows)
        {
            string[] cells = row.Split('|', StringSplitOptions.TrimEntries);
            string surface = cells[1];
            foreach (string citation in cells[4].Split(',', StringSplitOptions.TrimEntries))
            {
                await Assert.That(citation.StartsWith('`') && citation.EndsWith("Tests`", StringComparison.Ordinal)).IsTrue().Because(surface);
                await Assert.That(codec).Contains("Ghcp.CodecTests." + citation[1..^1]).Because(surface);
            }

            foreach (string id in ExpandIds(cells[3]))
                await Assert.That(mutationIds).Contains(id).Because(surface);
        }
    }

    private static IEnumerable<string> ExpandIds(string cell)
    {
        foreach (string entry in cell.Split(',', StringSplitOptions.TrimEntries))
        {
            string item = entry.Trim('`');
            if (item == "none")
                continue;
            string[] ends = item.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length == 1)
            {
                yield return item;
                continue;
            }

            int first = int.Parse(ends[0][1..], System.Globalization.CultureInfo.InvariantCulture);
            int last = int.Parse(ends[1][1..], System.Globalization.CultureInfo.InvariantCulture);
            for (int value = first; value <= last; value++)
                yield return $"u{value:D2}";
        }
    }

    private static string TestClass([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type) =>
        type.GetMethods().Any(method => method.IsDefined(typeof(TestAttribute), inherit: false))
            ? type.FullName!
            : throw new InvalidOperationException($"{type.FullName} has no tests");

    private static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!);

    private static async Task AssertSetAsync(IEnumerable<string> actual, IEnumerable<string> expected, string subject) =>
        await Assert.That(actual.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .SequenceEqual(expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))).IsTrue().Because(subject);
}
