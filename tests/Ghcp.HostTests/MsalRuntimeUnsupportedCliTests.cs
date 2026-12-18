using System.Globalization;
using System.Text.Json;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

public sealed class MsalRuntimeUnsupportedCliTests
{
    [Test, RunOn(OS.Linux | OS.MacOS), Timeout(10_000)]
    public async Task InstallOnUnsupportedPlatformExitsOneWithoutDownloading(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
        }, ct: ct);
        string home = Directory.CreateTempSubdirectory("ghcp-0019a-unsupported-").FullName;
        try
        {
            var environment = new TestHostEnvironment(home, new() { ["GHCP_HOME"] = home });
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            int exit = await GhcpCli.InvokeAsync(
                ["m365", "install", "--json"], output, error, environment, OutboundGuard.Configure);
            await Assert.That(exit).IsEqualTo(1);
            using JsonDocument document = JsonDocument.Parse(output.ToString());
            await Assert.That(document.RootElement.GetProperty("class").GetString()).IsEqualTo("Unavailable");
            await Assert.That(document.RootElement.GetProperty("cause").GetString())
                .Contains("M365 requires the Windows token broker");
            await Assert.That(error.ToString()).IsEqualTo("");
            await Assert.That(mock.Feed.CurrentSequence).IsEqualTo(0);
        }
        finally
        {
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }
}
