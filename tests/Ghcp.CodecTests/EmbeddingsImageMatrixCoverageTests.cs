using System.Reflection;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EmbeddingsImageMatrixCoverageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(EmbeddingsImageEvidence.Root(), relative));

    [Test]
    public async Task ParityDeltasCanonicalIrAndFixturesAreCovered(CancellationToken ct)
    {
        _ = ct;
        string parity = Read("docs/design/parity-matrix.md");
        string[] parityRows = parity.Split('\n');
        foreach (string surface in new[] { "`POST /embeddings`", "`POST /images/generations`", "`POST /images/edits`" })
        {
            await Assert.That(parityRows.Any(line =>
                line.Contains(surface, StringComparison.Ordinal)
                && line.Contains("| 0014a |", StringComparison.Ordinal))).IsTrue().Because(surface);
        }

        foreach (string delta in new[]
                 {
                     "auxiliary-json-safety", "auxiliary-content-type", "auxiliary-response-bytes",
                     "request-body-caps", "diagnostic-headers",
                 })
        {
            await Assert.That(DeltaIds.All.Contains(delta)).IsTrue().Because(delta);
            await Assert.That(parity).Contains("| `" + delta + "` |", StringComparison.Ordinal).Because(delta);
        }

        string canonical = Read("docs/design/canonical-ir.md");
        foreach (string slice in new[] { "Embeddings", "ImagesGenerations", "ImagesEdits" })
        {
            await Assert.That(canonical).Contains(slice, StringComparison.Ordinal).Because(slice);
        }

        await Assert.That(canonical.Contains("64 MiB", StringComparison.Ordinal)).IsTrue();

        string[] roots = EmbeddingsImageEvidence.FixtureRoots;
        await Assert.That(roots.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(roots.Length);
        foreach (string root in roots)
        {
            await Assert.That(Directory.Exists(Path.Combine(EmbeddingsImageEvidence.Root(), root))).IsTrue().Because(root);
            await Assert.That(File.Exists(Path.Combine(EmbeddingsImageEvidence.Root(), root, "manifest.json"))).IsTrue().Because(root);
        }

        foreach (string name in new[]
                 {
                     "EmbeddingsValidationTests", "EmbeddingsRequestRewriteTests", "ImagesValidationTests",
                     "ImagesMultipartTests", "ImagesStreamTests", "ImageModelAdmissionTests",
                     "EmbeddingsImageFixtureManifestTests", "EmbeddingsImageThresholdsTests",
                     "EmbeddingsImageMutationPlanTests", "EmbeddingsImageProvenanceTests",
                     "EmbeddingsImageMatrixCoverageTests",
                 })
        {
            string path = Path.Combine(EmbeddingsImageEvidence.Root(), "tests", "Ghcp.CodecTests", name + ".cs");
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
        }
    }
}
