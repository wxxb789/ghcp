namespace Ghcp.CodecTests;

public sealed class CliReleaseMatrixCoverageTests
{
    private static readonly (string[] Owners, string MutationCell, string[] Tests)[] ExpectedSurfaces =
    [
        (new[] { "`ClaudeCodeLaunchLine`", "`StartCommand`" }, "c01, c02, c03, c05, c06, c07",
            new[] { "ClaudeCodeLaunchLineTests", "ClaudeCodeModelChoiceTests", "ClaudeCodeStartTests" }),
        (new[] { "`Platform/ICommandShellDetector`", "`CommandShellResolver`" }, "c04",
            new[] { "ClaudeCodeShellDetectionTests" }),
        (new[] { "`.github/workflows/release.yml`" }, "none", new[] { "ReleaseWorkflowTests" }),
        (new[] { "`.harness/ReleaseAssets.fs`" }, "r01-r03", Array.Empty<string>()),
    ];

    private static readonly string[] TestProjects = new[] { "Ghcp.CodecTests", "Ghcp.HostTests" };

    [Test, Timeout(10_000)]
    public async Task ReleaseParityRowsStayMappedToTheirSlices(CancellationToken ct)
    {
        string design = Path.Combine(CliReleaseProvenanceTests.RepositoryRoot(), "docs", "design");
        string[] parity = await File.ReadAllLinesAsync(Path.Combine(design, "parity-matrix.md"), ct);
        string sliceMap = await File.ReadAllTextAsync(Path.Combine(design, "slice-map.md"), ct);
        (string Surface, string Slice)[] expected =
        [
            ("Env vars:", "GhcpConfiguration"),
            ("`start --claude-code/-c`", "ClaudeCodeLaunchLine"),
        ];
        foreach ((string surface, string slice) in expected)
        {
            string row = parity.Single(line => line.StartsWith("| " + surface, StringComparison.Ordinal));
            await Assert.That(row).Contains($"`{slice}`").Because(surface);
            await Assert.That(row).Contains("0021b").Because(surface);
        }

        string envRow = parity.Single(static line => line.StartsWith("| Env vars:", StringComparison.Ordinal));
        await Assert.That(envRow).Contains("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC");
        await Assert.That(envRow).Contains("ANTHROPIC_");
        await Assert.That(parity.Single(static line => line.StartsWith("| npm package distribution", StringComparison.Ordinal)))
            .Contains("0021b");
        await Assert.That(sliceMap).Contains("`ClaudeCodeLaunchLine`");
        await Assert.That(sliceMap).Contains("`ICommandShellDetector`");
        await Assert.That(sliceMap).Contains("`StartCommand` (0021b)");
        await ScopeCoverageSurfacesNameExistingSlicesMutationIdsAndTests(ct);
    }

    private static async Task ScopeCoverageSurfacesNameExistingSlicesMutationIdsAndTests(CancellationToken ct)
    {
        string root = CliReleaseProvenanceTests.RepositoryRoot();
        string[] goal = await File.ReadAllLinesAsync(Path.Combine(root, "goals", CliReleaseProvenanceTests.Goal + ".md"), ct);
        string[] rows = [.. goal.SkipWhile(static line => line != "#### Scope coverage surfaces").Skip(1)
            .TakeWhile(static line => !line.StartsWith("#### ", StringComparison.Ordinal))
            .Where(static line => line.StartsWith('|')).Skip(2)];

        await Assert.That(rows.Length).IsEqualTo(4);
        string[][] cellsByRow = [.. rows.Select(static row => row.Split('|', StringSplitOptions.TrimEntries))];
        (string[] Owners, string MutationCell, string[] Tests)[] expected = ExpectedSurfaces;

        for (int index = 0; index < expected.Length; index++)
        {
            string[] cells = cellsByRow[index];
            string surface = cells[1];
            foreach (string owner in expected[index].Owners)
            {
                await Assert.That(cells[2]).Contains(owner).Because(surface);
            }

            await Assert.That(cells[3]).Contains(expected[index].MutationCell).Because(surface);

            foreach (string testClass in expected[index].Tests)
            {
                await Assert.That(cells[4]).Contains($"`{testClass}`").Because(surface);
                string[] paths = [.. TestProjects
                    .Select(project => Path.Combine(root, "tests", project, testClass + ".cs")).Where(File.Exists)];
                await Assert.That(paths.Length).IsEqualTo(1).Because($"{surface}: {testClass}");
                string declaration = await File.ReadAllTextAsync(paths[0], ct);
                await Assert.That(declaration).Contains($"class {testClass}").Because(surface);
            }
        }

        await Assert.That(cellsByRow[3][4]).Contains("release-assets.archive");
        await Assert.That(cellsByRow[3][4]).Contains("release-assets.checksums");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
