using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

public sealed class HarnessBaselineTests
{
    [Test, Timeout(10_000)]
    public async Task RatchetAddsNoPath(CancellationToken ct)
    {
        string root = RepoRoot();
        string? baseline = await PrBaseline(root, ct);
        if (baseline is null)
        {
            return;
        }

        const string path = ".harness/loc-ratchet.txt";
        using var before = new StringReader(await TranslationEvidenceGit.Read(root, ct, "show", $"{baseline}:{path}"));
        using StreamReader after = File.OpenText(Path.Combine(root, path));
        string[] added = RatchetPaths(after).Except(RatchetPaths(before), StringComparer.Ordinal).ToArray();
        await Assert.That(added).IsEmpty().Because($"New LOC ratchet paths: {string.Join(", ", added)}");
    }

    [Test, Timeout(10_000)]
    public async Task AddedPackagesAreAllowedAndDocumented(CancellationToken ct)
    {
        string root = RepoRoot();
        string? baseline = await PrBaseline(root, ct);
        if (baseline is null)
        {
            return;
        }

        const string path = "Directory.Packages.props";
        XDocument before = XDocument.Parse(await TranslationEvidenceGit.Read(root, ct, "show", $"{baseline}:{path}"));
        XDocument after = XDocument.Load(Path.Combine(root, path));
        string[] added = PackageIds(after).Except(PackageIds(before), StringComparer.OrdinalIgnoreCase).ToArray();
        if (added.Length == 0)
        {
            return;
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string changed in await TranslationEvidenceGit.AddedOrModifiedPaths(root, baseline, ct))
        {
            string[] segments = changed.Split('/');
            if (segments is ["docs", "evidence", _, "allowed-packages.json"])
            {
                string json = await TranslationEvidenceGit.Read(root, ct, "show", $"HEAD:{changed}");
                using JsonDocument allowlist = JsonDocument.Parse(json);
                allowed.UnionWith(TranslationEvidenceCases.Names(allowlist));
            }
        }

        using JsonDocument rows = FixtureJson.ReadDocument(Path.Combine(root, Probes, "aot-rows.json"));
        var documented = new HashSet<string>(TranslationEvidenceCases.Names(rows), StringComparer.OrdinalIgnoreCase);
        string[] unapproved = added.Where(id => !allowed.Contains(id)).ToArray();
        string[] undocumented = added.Where(id => !documented.Contains(id)).ToArray();
        await Assert.That(unapproved).IsEmpty().Because($"Packages missing from changed allowlists: {string.Join(", ", unapproved)}");
        await Assert.That(undocumented).IsEmpty().Because($"Packages missing from the AOT dependency table: {string.Join(", ", undocumented)}");
    }

    private static async Task<string?> PrBaseline(string root, CancellationToken ct)
    {
        string baseline = await TranslationEvidenceGit.Revision(root, ct, "merge-base", "HEAD", "origin/main");
        string head = await TranslationEvidenceGit.Revision(root, ct, "rev-parse", "HEAD");
        return baseline == head ? null : baseline;
    }

    private static IEnumerable<string> PackageIds(XDocument document)
    {
        XElement project = document.Root!;
        return project.Descendants(project.Name.Namespace + "PackageVersion")
            .Select(item => (string?)item.Attribute("Include")).OfType<string>();
    }

    private static IEnumerable<string> RatchetPaths(TextReader input)
    {
        while (input.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            // The ratchet format is a two-column TSV: a repository path, then its maximum line count.
            int delimiter = 0;
            while (delimiter < line.Length && line[delimiter] != '\t')
            {
                delimiter++;
            }

            if (delimiter == 0 || delimiter == line.Length
                || !int.TryParse(line.AsSpan(delimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                throw new InvalidDataException($"Invalid LOC ratchet row: {line}");
            }

            yield return line[..delimiter];
        }
    }
}
