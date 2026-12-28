namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsMatrixCoverageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(DecisionsEvidence.Root(), relative));

    [Test]
    public async Task ParityDeltasCanonicalIrAndFixturesAreCovered(CancellationToken ct)
    {
        _ = ct;
        string parity = Read("docs/design/parity-matrix.md");
        string[] parityRows = parity.Split('\n');
        foreach (string surface in new[] { "`POST /decisions`", "`POST /systemone`" })
        {
            await Assert.That(parityRows.Any(line =>
                line.Contains(surface, StringComparison.Ordinal)
                && line.Contains("| 0014b |", StringComparison.Ordinal))).IsTrue().Because(surface);
        }

        foreach (string delta in new[]
                 {
                     "auxiliary-json-safety", "auxiliary-content-type", "auxiliary-response-bytes",
                     "diagnostic-headers",
                 })
        {
            await Assert.That(DeltaIds.All.Contains(delta)).IsTrue().Because(delta);
            await Assert.That(parity).Contains("| `" + delta + "` |", StringComparison.Ordinal).Because(delta);
            if (delta != "diagnostic-headers")
            {
                await Assert.That(parityRows.Count(line => line.StartsWith("| `" + delta + "` |", StringComparison.Ordinal)))
                    .IsEqualTo(1).Because(delta);
            }
        }

        string diagnosticRow = parityRows.Single(line => line.StartsWith("| `diagnostic-headers` |", StringComparison.Ordinal));
        await Assert.That(diagnosticRow.Contains("Decisions", StringComparison.Ordinal)).IsTrue();
        await Assert.That(diagnosticRow.Contains("SystemOne", StringComparison.Ordinal)).IsTrue();

        string canonical = Read("docs/design/canonical-ir.md");
        await Assert.That(canonical.Contains("DecisionQuestionSet", StringComparison.Ordinal)).IsTrue();
        await Assert.That(canonical.Contains("2 + 2", StringComparison.Ordinal)).IsTrue();
        await Assert.That(canonical.Contains("invalid_upstream_decisions_response", StringComparison.Ordinal)).IsTrue();

        string[] roots = DecisionsEvidence.FixtureRoots;
        await Assert.That(roots.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(roots.Length);
        foreach (string root in roots)
        {
            await Assert.That(Directory.Exists(Path.Combine(DecisionsEvidence.Root(), root))).IsTrue().Because(root);
            await Assert.That(File.Exists(Path.Combine(DecisionsEvidence.Root(), root, "manifest.json"))).IsTrue()
                .Because(root);
        }

        foreach (string name in new[]
                 {
                     "DecisionsValidationTests", "DecisionsNativeTests", "DecisionsRequestTranslationTests",
                     "DecisionsResponseTranslationTests", "DecisionsErrorNormalizationTests",
                     "SystemOneValidationTests", "SystemOneResponseTests", "DecisionsModelAdmissionTests",
                     "DecisionsAdapterCountTests", "DecisionsFixtureManifestTests", "DecisionsThresholdsTests",
                     "DecisionsMutationPlanTests", "DecisionsProvenanceTests", "DecisionsMatrixCoverageTests",
                 })
        {
            string path = Path.Combine(DecisionsEvidence.Root(), "tests", "Ghcp.CodecTests", name + ".cs");
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
        }

        foreach (string name in new[] { "DecisionsRouteTests", "SystemOneRouteTests" })
        {
            string path = Path.Combine(DecisionsEvidence.Root(), "tests", "Ghcp.HostTests", name + ".cs");
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
        }
    }
}
