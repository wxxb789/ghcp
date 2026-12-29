using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TUnit.Core;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardRequestsMatrixCoverageTests
{
    [Test]
    public async Task EveryScopeCitesKnownTestsSuitesMutationsAndScreenshots(CancellationToken ct)
    {
        using JsonDocument coverage = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath("scope-coverage.json"), ct);
        using JsonDocument suites = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath("ui-counts.json"), ct);
        using JsonDocument plan = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath("probes", "mutation-plan.json"), ct);
        using JsonDocument cases = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.FixturePath("e2e-cases.json"), ct);

        JsonElement matrix = coverage.RootElement;
        await Assert.That(matrix.GetProperty("schema").GetInt32()).IsEqualTo(1);
        await AssertSetAsync(matrix.GetProperty("scopes").EnumerateArray().Select(row => row.GetProperty("scope").GetString()!),
            ["requests-view", "router-poller-shortcuts", "e2e-browser", "ci-evidence"], "scope names");
        await AssertSetAsync(Strings(matrix.GetProperty("parityTags")),
            ["dashboard-ui-tooling", "dashboard-ui-embedded-build", "dashboard-ui-brand", "dashboard-ui-e2e-harness"], "parity activation tags");

        string[] codec =
        [
            TestClass(typeof(DashboardRequestsThresholdsTests)),
            TestClass(typeof(DashboardRequestsMutationPlanTests)),
            TestClass(typeof(DashboardRequestsProvenanceTests)),
            TestClass(typeof(DashboardRequestsMatrixCoverageTests)),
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
            {
                await Assert.That(codec.Contains(name, StringComparer.Ordinal)).IsTrue().Because(name);
            }

            foreach (string suite in vitest)
            {
                await Assert.That(suiteNames.Contains(suite, StringComparer.Ordinal)).IsTrue().Because(suite);
            }

            foreach (string id in Strings(row.GetProperty("mutations")))
            {
                await Assert.That(mutationIds.Contains(id, StringComparer.Ordinal)).IsTrue().Because(id);
            }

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
