using System.Net;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

/// <summary>
/// A 200 catalog whose strings hold a lone UTF-16 surrogate: ghc-proxy's `JSON.parse`/`JSON.stringify`
/// round-trips it and serves 200 (delta catalog-invalid-utf16), while ghcp rejects it as a controlled
/// catalog error and never caches it, so every later `/models` cannot inherit the failure.
/// </summary>
public sealed class CatalogInvalidStringTests
{
    private const string SurrogateIdCatalog = """{"data":[{"id":"\uD800"}]}""";

    private const string SurrogateVendorCatalog = """{"data":[{"id":"m","vendor":"\uD800"}]}""";

    private const string ValidCatalog = """{"data":[{"id":"m","vendor":"Vendor","name":"Model"}]}""";

    [Test]
    [Timeout(30_000)]
    public async Task StartupWithALoneSurrogateIdExitsOneWithTheReason(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(SurrogateIdCatalog);

        (int exitCode, string error) = await StartAsync(mock, ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).IsEqualTo(
            "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
            + Environment.NewLine
            + "ghcp: the model catalog has an id that is not valid UTF-16" + Environment.NewLine);
    }

    [Test]
    [Timeout(30_000)]
    public async Task StartupWithALoneSurrogateVendorExitsOneWithTheReason(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(SurrogateVendorCatalog);

        (int exitCode, string error) = await StartAsync(mock, ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).IsEqualTo(
            "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
            + Environment.NewLine
            + "ghcp: the model catalog has a vendor that is not valid UTF-16" + Environment.NewLine);
    }

    [Test]
    [Timeout(30_000)]
    public async Task LazyLoadOfALoneSurrogateVendorGivesTheErrorEnvelopeAndIsNotCached(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        // An empty catalog loads at startup and leaves the cache cold, so the first /models call
        // fetches again and sees the lone surrogate.
        mock.Control.SetModelsBody("""{"data":[]}""");
        await using CatalogProduct product = await CatalogProduct.StartAsync(mock.Url);
        mock.Control.SetModelsBody(SurrogateVendorCatalog);

        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using HttpResponseMessage failed = await client.GetAsync($"{product.Url}/models", ct);
        string failedBody = await failed.Content.ReadAsStringAsync(ct);

        await Assert.That((int)failed.StatusCode).IsEqualTo(500);
        await Assert.That(failedBody).IsEqualTo(
            """{"error":{"message":"the model catalog has a vendor that is not valid UTF-16","type":"error"}}""");

        mock.Control.SetModelsBody(ValidCatalog);
        using HttpResponseMessage retried = await client.GetAsync($"{product.Url}/models", ct);
        string retriedBody = await retried.Content.ReadAsStringAsync(ct);

        await Assert.That((int)retried.StatusCode).IsEqualTo(200);
        await Assert.That(retriedBody).IsEqualTo(
            """{"object":"list","data":[{"id":"m","object":"model","type":"model","created":0,"created_at":"1970-01-01T00:00:00.000Z","owned_by":"Vendor","display_name":"Model"}],"has_more":false}""");
    }

    private static async Task<(int ExitCode, string Error)> StartAsync(HostMockServer mock, CancellationToken ct)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-catalog-invalid-string");

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                },
                environment,
                TimeProvider.System,
                output,
                error,
                ct);

            await Assert.That(output.ToString()).IsEmpty();
            return (exitCode, error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
