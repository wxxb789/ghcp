using Ghcp.Platform.Windows;

namespace Ghcp.HostTests;

public sealed class MsalRuntimeRedirectPredicateTests
{
    [Test, Timeout(10_000)]
    [Arguments("https://globalcdn.nuget.org/package.nupkg", true)]
    [Arguments("https://nuget.org/package.nupkg", true)]
    [Arguments("http://www.nuget.org/package.nupkg", false)]
    [Arguments("https://nuget.org.attacker.test/package.nupkg", false)]
    [Arguments("https://evilnuget.org/package.nupkg", false)]
    public async Task NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix(
        string url, bool expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(MsalRuntimeDownload.IsNuGetRedirect(new Uri(url))).IsEqualTo(expected);
    }
}
