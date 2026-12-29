using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TUnit.Core;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardShellMatrixCoverageTests
{
    [Test]
    public async Task EveryScopeCitesKnownTestsSuitesMutationsAndSmokeChecks(CancellationToken ct)
    {
        using JsonDocument coverage = await DashboardShellEvidence.ReadAsync(DashboardShellEvidence.EvidencePath("scope-coverage.json"), ct);
        using JsonDocument suites = await DashboardShellEvidence.ReadAsync(DashboardShellEvidence.EvidencePath("ui-counts.json"), ct);
        using JsonDocument plan = await DashboardShellEvidence.ReadAsync(DashboardShellEvidence.EvidencePath("probes", "mutation-plan.json"), ct);

        JsonElement matrix = coverage.RootElement;
        await Assert.That(matrix.GetProperty("schema").GetInt32()).IsEqualTo(1);
        await AssertSetAsync(matrix.GetProperty("scopes").EnumerateArray().Select(row => row.GetProperty("scope").GetString()!),
            ["serving", "tooling-contract-ts", "shell-overview", "ci-evidence"], "scope names");
        await AssertSetAsync(Strings(matrix.GetProperty("parityTags")),
            ["dashboard-ui-tooling", "dashboard-ui-embedded-build", "dashboard-ui-brand", "dashboard-ui-e2e-harness"], "parity activation tags");

        string[] codec =
        [
            TestClass(typeof(DashboardAssetIndexTests)),
            TestClass(typeof(StartupBannerTests)),
            TestClass(typeof(DashboardContractExportTests)),
            TestClass(typeof(DashboardShellProvenanceTests)),
            TestClass(typeof(DashboardShellThresholdsTests)),
            TestClass(typeof(DashboardShellMutationPlanTests)),
            TestClass(typeof(DashboardShellMatrixCoverageTests)),
        ];
        var host = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DashboardShellRouteTests"] = "FixedAssetsServeWithExactContentTypes",
            ["DashboardStartupBannerTests"] = "WildcardBindStillPrintsTheLoopbackDashboardUrl",
            ["BannerDrainTests"] = "BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks",
        };
        string[] suiteNames = [.. suites.RootElement.EnumerateArray().Select(row => row.GetProperty("suite").GetString()!)];
        string[] mutationIds = [.. plan.RootElement.GetProperty("entries").EnumerateArray().Select(row => row.GetProperty("id").GetString()!)];
        var seenSuites = new HashSet<string>(StringComparer.Ordinal);
        var seenMutations = new HashSet<string>(StringComparer.Ordinal);
        var seenSmoke = new HashSet<string>(StringComparer.Ordinal);
        var seenTests = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement row in matrix.GetProperty("scopes").EnumerateArray())
        {
            string scope = row.GetProperty("scope").GetString()!;
            string[] tests = [.. Strings(row.GetProperty("tests"))];
            string[] vitest = [.. Strings(row.GetProperty("vitest"))];
            await Assert.That(tests.Length + vitest.Length).IsGreaterThan(0).Because(scope);
            foreach (string name in tests)
            {
                if (!seenTests.Add(name))
                {
                    continue;
                }

                const string hostPrefix = "Ghcp.HostTests.";
                if (name.StartsWith(hostPrefix, StringComparison.Ordinal))
                {
                    string shortName = name[hostPrefix.Length..];
                    await Assert.That(host.TryGetValue(shortName, out string? method)
                        && await DashboardShellEvidence.HostProofExistsAsync(shortName, method, ct)).IsTrue().Because(name);
                }
                else
                {
                    await Assert.That(codec.Contains(name, StringComparer.Ordinal)).IsTrue().Because(name);
                }
            }

            seenSuites.UnionWith(vitest);
            seenMutations.UnionWith(Strings(row.GetProperty("mutations")));
            seenSmoke.UnionWith(Strings(row.GetProperty("smoke")));
        }

        await AssertSetAsync(seenSuites, suiteNames, "Vitest suite citations");
        await AssertSetAsync(seenMutations, mutationIds, "mutation citations");
        await AssertSetAsync(seenSmoke, DashboardShellEvidence.SmokeChecks, "smoke check citations");
    }

    private static string TestClass([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type) =>
        type.GetMethods().Any(method => method.IsDefined(typeof(TestAttribute), inherit: false))
            ? type.FullName!
            : throw new InvalidOperationException($"{type.FullName} has no tests");

    private static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!);

    private static async Task AssertSetAsync(IEnumerable<string> actual, IEnumerable<string> expected, string subject) =>
        await Assert.That(actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal))).IsTrue().Because(subject);
}
