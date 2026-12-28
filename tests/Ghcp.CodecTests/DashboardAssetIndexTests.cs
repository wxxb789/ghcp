using System.Text;
using Ghcp.Features.DashboardShell;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAssetIndexTests
{
    private const string ManifestName = DashboardAssetIndex.ManifestResourceName;

    private static Dictionary<string, byte[]> FixtureResources()
    {
        // The two `.js` fixtures carry a `.txt` suffix because filetype-guard bans tracked .js files;
        // the logical resource name and the manifest content type stay the real Dashboard paths.
        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach ((string relative, string logical) in new[]
        {
            ("manifest.json", ManifestName),
            ("index.html", "dashboard/index.html"),
            ("index.html.br", "dashboard/index.html.br"),
            ("index.html.gz", "dashboard/index.html.gz"),
            ("assets/app.js.txt", "dashboard/assets/app.js"),
            ("assets/app.js.br", "dashboard/assets/app.js.br"),
            ("assets/app.js.gz", "dashboard/assets/app.js.gz"),
            ("assets/app.css", "dashboard/assets/app.css"),
            ("assets/app.css.br", "dashboard/assets/app.css.br"),
            ("assets/app.css.gz", "dashboard/assets/app.css.gz"),
            ("theme-init.js.txt", "dashboard/theme-init.js"),
            ("theme-init.js.br", "dashboard/theme-init.js.br"),
            ("theme-init.js.gz", "dashboard/theme-init.js.gz"),
        })
        {
            resources[logical] = File.ReadAllBytes(DashboardShellEvidence.FixturePath(relative));
        }

        return resources;
    }

    private static string ManifestText(Dictionary<string, byte[]> resources) =>
        Encoding.UTF8.GetString(resources[ManifestName]);

    private static Dictionary<string, byte[]> WithManifest(Dictionary<string, byte[]> resources, string manifest)
    {
        var copy = new Dictionary<string, byte[]>(resources, StringComparer.Ordinal)
        {
            [ManifestName] = Encoding.UTF8.GetBytes(manifest),
        };
        return copy;
    }

    [Test]
    public async Task FixtureManifestValidatesEveryVariant(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        DashboardAssetIndex index = DashboardAssetIndex.FromResources(resources);

        await Assert.That(index.IsEmpty).IsFalse();
        await Assert.That(index.Assets.Count).IsEqualTo(4);
        foreach ((string publicPath, string rawFile, string variantBase) in new[]
        {
            (DashboardAssetIndex.IndexPath, "index.html", "index.html"),
            (DashboardAssetIndex.AppScriptPath, "assets/app.js.txt", "assets/app.js"),
            (DashboardAssetIndex.AppStylePath, "assets/app.css", "assets/app.css"),
            (DashboardAssetIndex.ThemeInitPath, "theme-init.js.txt", "theme-init.js"),
        })
        {
            await Assert.That(index.TryGet(publicPath, out DashboardShellAsset asset)).IsTrue().Because(publicPath);
            await Assert.That(asset.Raw.Span.SequenceEqual(File.ReadAllBytes(DashboardShellEvidence.FixturePath(rawFile)))).IsTrue().Because(publicPath);
            await Assert.That(asset.Brotli.Span.SequenceEqual(File.ReadAllBytes(DashboardShellEvidence.FixturePath(variantBase + ".br")))).IsTrue().Because(publicPath);
            await Assert.That(asset.Gzip.Span.SequenceEqual(File.ReadAllBytes(DashboardShellEvidence.FixturePath(variantBase + ".gz")))).IsTrue().Because(publicPath);
        }
    }

    [Test]
    public async Task MissingFileFailsControlled(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        resources.Remove("dashboard/assets/app.css");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => DashboardAssetIndex.FromResources(resources))!;
        await Assert.That(error.Message.Contains("app.css", StringComparison.Ordinal)).IsTrue().Because(error.Message);
    }

    [Test]
    public async Task ExtraManifestEntryFailsControlled(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        string manifest = ManifestText(resources);
        int index = manifest.LastIndexOf("  ]", StringComparison.Ordinal);
        string extra =
            ",\n    {\n"
            + "      \"path\": \"/dashboard/extra.js\",\n"
            + "      \"contentType\": \"text/javascript; charset=utf-8\",\n"
            + "      \"rawSha256\": \"00\",\n      \"rawBytes\": 0,\n"
            + "      \"brSha256\": \"00\",\n      \"brBytes\": 0,\n"
            + "      \"gzipSha256\": \"00\",\n      \"gzipBytes\": 0\n"
            + "    }";
        string mutated = manifest.Insert(index, extra);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => DashboardAssetIndex.FromResources(WithManifest(resources, mutated)))!;
        await Assert.That(error.Message.Contains("exactly 4 files", StringComparison.Ordinal)).IsTrue().Because(error.Message);
    }

    [Test]
    public async Task UnsupportedSchemaFailsControlled(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        string mutated = ManifestText(resources).Replace("\"schema\": 1", "\"schema\": 2", StringComparison.Ordinal);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => DashboardAssetIndex.FromResources(WithManifest(resources, mutated)))!;
        await Assert.That(error.Message.Contains("schema 2", StringComparison.Ordinal)).IsTrue().Because(error.Message);
    }

    [Test]
    public async Task ContentTypeMismatchFailsControlled(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        string mutated = ManifestText(resources).Replace(
            "\"contentType\": \"text/css; charset=utf-8\"",
            "\"contentType\": \"text/plain; charset=utf-8\"",
            StringComparison.Ordinal);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => DashboardAssetIndex.FromResources(WithManifest(resources, mutated)))!;
        await Assert.That(error.Message.Contains("content type", StringComparison.Ordinal)).IsTrue().Because(error.Message);
    }

    [Test]
    public async Task ManifestHashMismatchFails(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        string manifest = ManifestText(resources);
        foreach ((string variant, string detail) in new[]
        {
            ("rawSha256", "raw SHA-256"),
            ("brSha256", "br SHA-256"),
            ("gzipSha256", "gzip SHA-256"),
        })
        {
            int start = manifest.IndexOf($"\"{variant}\": \"", StringComparison.Ordinal);
            int valueStart = start + variant.Length + 5;
            string hex = manifest.Substring(valueStart, 64);
            string mutated = manifest.Remove(valueStart, 1).Insert(valueStart, hex[0] == '0' ? "1" : "0");
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => DashboardAssetIndex.FromResources(WithManifest(resources, mutated)))!;
            await Assert.That(error.Message.Contains(detail, StringComparison.Ordinal)).IsTrue().Because(variant + ": " + error.Message);
        }
    }

    [Test]
    public async Task ResourcePathMappingUsesSiblingVariants(CancellationToken ct)
    {
        Dictionary<string, byte[]> resources = FixtureResources();
        // The brotli sibling of theme-init.js is the only corrupted resource: the index must map
        // `dashboard/theme-init.js.br` to that asset's brotli bytes and reject the mismatch.
        resources["dashboard/theme-init.js.br"] = Encoding.UTF8.GetBytes(new string('x', resources["dashboard/theme-init.js.br"].Length));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => DashboardAssetIndex.FromResources(resources))!;
        await Assert.That(error.Message.Contains("/dashboard/theme-init.js", StringComparison.Ordinal)).IsTrue().Because(error.Message);
        await Assert.That(error.Message.Contains("br SHA-256", StringComparison.Ordinal)).IsTrue().Because(error.Message);
    }

    [Test]
    public async Task ManifestIsNeverServed(CancellationToken ct)
    {
        DashboardAssetIndex index = DashboardAssetIndex.FromResources(FixtureResources());

        string assets = string.Join(",", index.Assets.Keys.OrderBy(static key => key, StringComparer.Ordinal));
        string ordered = string.Join(",", DashboardAssetIndex.OrderedPaths.OrderBy(static key => key, StringComparer.Ordinal));
        await Assert.That(assets).IsEqualTo(ordered);
        await Assert.That(index.TryGet(ManifestName, out _)).IsFalse();
        await Assert.That(index.TryGet("/dashboard/manifest.json", out _)).IsFalse();
        await Assert.That(DashboardAssetIndex.Empty.IsEmpty).IsTrue();
        await Assert.That(DashboardAssetIndex.FromResources(new Dictionary<string, byte[]>()).IsEmpty).IsTrue();
    }
}
