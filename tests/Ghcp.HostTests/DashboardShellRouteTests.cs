using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ghcp.Features.DashboardShell;
using Ghcp.Features.RequestActivity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardShellRouteTests
{
    private const string Csp =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; object-src 'none'";

    private const string ForbiddenBody =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""";

    private const string NotBuiltJson =
        """{"error":{"message":"Dashboard UI is not built.","type":"invalid_request_error"}}""";

    private const string Html =
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">"
        + "<script src=\"/dashboard/theme-init.js\"></script><title>ghcp</title></head>"
        + "<body><div id=\"app\"></div></body></html>";

    private static readonly (string Path, string ContentType, string Raw)[] Files =
    [
        (DashboardAssetIndex.IndexPath, "text/html; charset=utf-8", Html),
        (DashboardAssetIndex.AppScriptPath, "text/javascript; charset=utf-8", "console.log('ghcp app')"),
        (DashboardAssetIndex.AppStylePath, "text/css; charset=utf-8", ":root{color-scheme:dark light}"),
        (DashboardAssetIndex.ThemeInitPath, "text/javascript; charset=utf-8", "document.documentElement.dataset.theme='dark'"),
    ];

    private static byte[] Brotli(string raw) => Encoding.UTF8.GetBytes("br:" + raw);

    private static byte[] Gzip(string raw) => Encoding.UTF8.GetBytes("gz:" + raw);

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static Dictionary<string, byte[]> Resources()
    {
        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var manifest = new StringBuilder("""{"schema":1,"files":[""");
        for (int index = 0; index < Files.Length; index++)
        {
            (string path, string contentType, string rawText) = Files[index];
            byte[] raw = Encoding.UTF8.GetBytes(rawText);
            byte[] brotli = Brotli(rawText);
            byte[] gzip = Gzip(rawText);
            string name = "dashboard" + path["/dashboard".Length..];
            resources[name] = raw;
            resources[name + ".br"] = brotli;
            resources[name + ".gz"] = gzip;
            if (index > 0)
            {
                manifest.Append(',');
            }

            manifest.Append($$"""{"path":"{{path}}","contentType":"{{contentType}}","rawSha256":"{{Hash(raw)}}","rawBytes":{{raw.Length}},"brSha256":"{{Hash(brotli)}}","brBytes":{{brotli.Length}},"gzipSha256":"{{Hash(gzip)}}","gzipBytes":{{gzip.Length}}}""");
        }

        manifest.Append("]}");
        resources[DashboardAssetIndex.ManifestResourceName] = Encoding.UTF8.GetBytes(manifest.ToString());
        return resources;
    }

    private static DashboardAssetIndex EmbeddedIndex() => DashboardAssetIndex.FromResources(Resources());

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app,
        string path,
        string? host = null,
        string? origin = null,
        string? fetchSite = null,
        string? acceptEncoding = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
        }

        if (acceptEncoding is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        }

        return app.Client.SendAsync(request, ct);
    }

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response, string because)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store").Because(because);
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin").Because(because);
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer").Because(because);
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff").Because(because);
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY").Because(because);
    }

    private static Task<TestApp> StartWithUiAsync() =>
        HostFixture.StartAsync(
            timeProvider: new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero)),
            configureBuilder: builder => builder.Services.AddSingleton(EmbeddedIndex()));

    private static Task<TestApp> StartWithoutUiAsync() =>
        HostFixture.StartAsync(
            timeProvider: new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero)),
            configureBuilder: builder => builder.Services.AddSingleton(DashboardAssetIndex.Empty));

    [Test]
    public async Task ShellServesEmbeddedHtmlWithCspAndBaseHeaders(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.ToString()).IsEqualTo("text/html; charset=utf-8");
        await Assert.That(Header(response, "content-security-policy")).IsEqualTo(Csp);
        await Assert.That(Header(response, "vary")).IsEqualTo("Accept-Encoding");
        await AssertBaseHeadersAsync(response, "shell");
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(Html);
        await Assert.That(response.Content.Headers.Contains("last-modified")).IsFalse();
        await Assert.That(response.Headers.Contains("etag")).IsFalse();
    }

    [Test]
    public async Task FixedAssetsServeWithExactContentTypes(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        foreach ((string path, string contentType, string raw) in Files[1..])
        {
            using HttpResponseMessage response = await SendAsync(app, path, acceptEncoding: "identity", ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(path);
            await Assert.That(response.Content.Headers.ContentType?.ToString()).IsEqualTo(contentType).Because(path);
            await Assert.That(Header(response, "vary")).IsEqualTo("Accept-Encoding").Because(path);
            await AssertBaseHeadersAsync(response, path);
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(raw).Because(path);
        }
    }

    [Test]
    public async Task AssetsServeIdentityBrotliAndGzipVariants(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        string rawText = Files[1].Raw;

        using HttpResponseMessage brotli = await SendAsync(app, DashboardAssetIndex.AppScriptPath, acceptEncoding: "br, gzip", ct: ct);
        await Assert.That((int)brotli.StatusCode).IsEqualTo(200);
        await Assert.That(string.Join(",", brotli.Content.Headers.ContentEncoding)).IsEqualTo("br");
        await Assert.That(await brotli.Content.ReadAsStringAsync(ct)).IsEqualTo(Encoding.UTF8.GetString(Brotli(rawText)));

        using HttpResponseMessage gzip = await SendAsync(app, DashboardAssetIndex.AppScriptPath, acceptEncoding: "gzip", ct: ct);
        await Assert.That(string.Join(",", gzip.Content.Headers.ContentEncoding)).IsEqualTo("gzip");
        await Assert.That(await gzip.Content.ReadAsStringAsync(ct)).IsEqualTo(Encoding.UTF8.GetString(Gzip(rawText)));

        using HttpResponseMessage identity = await SendAsync(app, DashboardAssetIndex.AppScriptPath, acceptEncoding: "identity", ct: ct);
        await Assert.That(identity.Content.Headers.ContentEncoding).IsEmpty();
        await Assert.That(await identity.Content.ReadAsStringAsync(ct)).IsEqualTo(rawText);
    }

    [Test]
    public async Task AcceptEncodingQualityAndWildcardFallback(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        string path = DashboardAssetIndex.ThemeInitPath;

        using (HttpResponseMessage zeroQuality = await SendAsync(app, path, acceptEncoding: "br;q=0, gzip", ct: ct))
        {
            await Assert.That(string.Join(",", zeroQuality.Content.Headers.ContentEncoding)).IsEqualTo("gzip");
        }

        using (HttpResponseMessage wildcard = await SendAsync(app, path, acceptEncoding: "*", ct: ct))
        {
            await Assert.That(string.Join(",", wildcard.Content.Headers.ContentEncoding)).IsEqualTo("br");
        }

        using (HttpResponseMessage denied = await SendAsync(app, path, acceptEncoding: "*;q=0", ct: ct))
        {
            await Assert.That(denied.Content.Headers.ContentEncoding).IsEmpty();
        }

        using (HttpResponseMessage unsupported = await SendAsync(app, path, acceptEncoding: "deflate", ct: ct))
        {
            await Assert.That(unsupported.Content.Headers.ContentEncoding).IsEmpty();
        }
    }

    [Test]
    public async Task AssetsCarryNoCspAndNoValidators(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        foreach ((string path, _, _) in Files[1..])
        {
            using HttpResponseMessage response = await SendAsync(app, path, ct: ct);
            await Assert.That(Header(response, "content-security-policy")).IsNull().Because(path);
            await Assert.That(response.Headers.Contains("etag")).IsFalse().Because(path);
            await Assert.That(response.Content.Headers.Contains("last-modified")).IsFalse().Because(path);
        }
    }

    [Test]
    public async Task MissingUiShellServesNotBuiltPage(CancellationToken ct)
    {
        await using TestApp app = await StartWithoutUiAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.ServiceUnavailable);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/html");
        await Assert.That(Header(response, "content-security-policy")).IsEqualTo(Csp);
        await AssertBaseHeadersAsync(response, "not built");
        string body = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(body.StartsWith("<!doctype html>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<title>Dashboard not built</title>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("<h1>Dashboard not built</h1>", StringComparison.Ordinal)).IsTrue();
        await Assert.That(body.Contains("dotnet fsi build.fsx -- ui", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task MissingUiAssetsServeJsonEnvelope(CancellationToken ct)
    {
        await using TestApp app = await StartWithoutUiAsync();
        foreach ((string path, _, _) in Files[1..])
        {
            using HttpResponseMessage response = await SendAsync(app, path, ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.ServiceUnavailable).Because(path);
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(path);
            await Assert.That(Header(response, "content-security-policy")).IsNull().Because(path);
            await AssertBaseHeadersAsync(response, path);
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(NotBuiltJson).Because(path);
        }
    }

    [Test]
    public async Task UnknownAssetPathIs404WithoutBaseHeaders(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        foreach (string path in new[] { "/dashboard/assets/nope.js", "/dashboard/other.html", "/dashboard/api/nope" })
        {
            using HttpResponseMessage response = await SendAsync(app, path, ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.NotFound).Because(path);
            await Assert.That(Header(response, "x-frame-options")).IsNull().Because(path);
            await Assert.That(Header(response, "cache-control")).IsNotEqualTo("no-store").Because(path);
        }
    }

    [Test]
    public async Task GuardRejectsForeignOriginOnShellAndAsset(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        foreach (string path in new[] { "/dashboard", DashboardAssetIndex.AppStylePath })
        {
            using HttpResponseMessage response = await SendAsync(app, path, origin: "http://evil.example", ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.Forbidden).Because(path);
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody).Because(path);
            await Assert.That(Header(response, "content-security-policy")).IsNull().Because(path);
            await AssertBaseHeadersAsync(response, path);
        }
    }

    [Test]
    public async Task GuardRejectsCrossSiteFetchSite(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard", fetchSite: "cross-site", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.Forbidden);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
        await AssertBaseHeadersAsync(response, "cross-site");
    }

    [Test]
    public async Task GuardRejectsNonLoopbackHost(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard", host: "example.com", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo((int)HttpStatusCode.Forbidden);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
        await AssertBaseHeadersAsync(response, "non-loopback host");
    }

    [Test]
    public async Task ShellRequestsAreExcludedFromRequestActivity(CancellationToken ct)
    {
        await using TestApp app = await StartWithUiAsync();
        using (HttpResponseMessage shell = await SendAsync(app, "/dashboard", ct: ct))
        {
            await Assert.That((int)shell.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage asset = await SendAsync(app, DashboardAssetIndex.AppScriptPath, ct: ct))
        {
            await Assert.That((int)asset.StatusCode).IsEqualTo(200);
        }

        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Recent).IsEmpty();
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(0, 0, 0, 0));
    }

}
