namespace Ghcp.CodecTests;

public sealed class CliOpsMatrixCoverageTests
{
    private static readonly string[] TestProjects = ["Ghcp.CodecTests", "Ghcp.HostTests"];

    [Test, Timeout(10_000)]
    public async Task CliOpsParityRowsStayMappedToTheirSlices(CancellationToken ct)
    {
        string design = Path.Combine(CliOpsProvenanceTests.RepositoryRoot(), "docs", "design");
        string[] parity = await File.ReadAllLinesAsync(Path.Combine(design, "parity-matrix.md"), ct);
        string sliceMap = await File.ReadAllTextAsync(Path.Combine(design, "slice-map.md"), ct);
        // Resolve the goal's base-relative row anchors by surface, not current file line numbers.
        (string Surface, string Slice)[] expected =
        [
            ("Env vars:", "GhcpConfiguration"),
            ("`start --dump-failed-payloads/-D`", "FailedPayloadDump"),
            ("`debug [--json]`", "DebugCommand"),
            ("`selfcheck [--json]`", "SelfcheckCommand"),
        ];
        foreach ((string surface, string slice) in expected)
        {
            string row = parity.Single(line => line.StartsWith("| " + surface, StringComparison.Ordinal));
            await Assert.That(row).Contains($"`{slice}`").Because(surface);
            await Assert.That(row).Contains("0021a").Because(surface);
        }

        await Assert.That(parity.Single(static line => line.StartsWith("| Env vars:", StringComparison.Ordinal)))
            .Contains("`DUMP_FAILED_PAYLOADS`");
        foreach (string slice in expected.Skip(1).Select(static row => row.Slice))
        {
            await Assert.That(sliceMap).Contains($"`{slice}`");
        }
    }

    [Test, Timeout(10_000)]
    public async Task ScopeCoverageSurfacesNameExistingTestClassesAndMutationIds(CancellationToken ct)
    {
        string root = CliOpsProvenanceTests.RepositoryRoot();
        string[] goal = await File.ReadAllLinesAsync(Path.Combine(root, "goals", CliOpsProvenanceTests.Goal + ".md"), ct);
        string[] rows = [.. goal.SkipWhile(static line => line != "#### Scope coverage surfaces").Skip(1)
            .TakeWhile(static line => !line.StartsWith("#### ", StringComparison.Ordinal))
            .Where(static line => line.StartsWith('|')).Skip(2)];

        await Assert.That(rows.Length).IsEqualTo(4);
        foreach (string row in rows)
        {
            string[] cells = row.Split('|', StringSplitOptions.TrimEntries);
            string surface = cells[1];
            string mutations = cells[3];
            if (surface.StartsWith("`cli-contract ", StringComparison.Ordinal))
            {
                await Assert.That(mutations).StartsWith("none (generator guard");
            }
            else
            {
                string[] ids = mutations.Split('-');
                await Assert.That(ids.Length is 1 or 2 && ids.All(IsMutationId)).IsTrue().Because(surface);
            }

            foreach (string citation in cells[4].Split(',', StringSplitOptions.TrimEntries))
            {
                await Assert.That(citation.StartsWith('`') && citation.EndsWith("Tests`", StringComparison.Ordinal)).IsTrue().Because(surface);
                string testClass = citation[1..^1];
                string[] paths = [.. TestProjects
                    .Select(project => Path.Combine(root, "tests", project, testClass + ".cs")).Where(File.Exists)];
                await Assert.That(paths.Length).IsEqualTo(1).Because($"{surface}: {testClass}");
                string declaration = await File.ReadAllTextAsync(paths[0], ct);
                await Assert.That(declaration).Contains($"class {testClass}").Because(surface);
            }
        }
    }

    private static bool IsMutationId(string id) => id.Length == 3 && id[1] == '0'
        && id[0] is 'd' or 's' or 'f' && id[2] >= '1' && id[2] <= (id[0] == 's' ? '5' : '4');
}
