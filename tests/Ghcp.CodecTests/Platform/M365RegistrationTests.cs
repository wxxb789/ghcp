using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests.Platform;

public sealed class M365RegistrationTests
{
    [Test, Timeout(10_000)]
    public async Task RegistersNamedBackendsAndUnsupportedValuesOnEveryPlatform(CancellationToken ct)
    {
        string appDirectory = Path.Combine(Path.GetTempPath(), "ghcp-registration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appDirectory);
        try
        {
            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, new FakePlatformEnvironment(
                home: appDirectory, vars: new() { ["GHCP_HOME"] = appDirectory }));
            await using ServiceProvider provider = services.BuildServiceProvider();
            Dictionary<string, IM365TokenBroker> brokers = provider.GetServices<IM365TokenBroker>().ToDictionary(
                broker => broker.Name, StringComparer.Ordinal);
            await Assert.That(brokers.Keys.Order(StringComparer.Ordinal).SequenceEqual(["msal", "winrt"])).IsTrue();

            if (OperatingSystem.IsWindows())
            {
                await Assert.That(brokers["winrt"] is WinRtM365TokenBroker).IsTrue();
                await Assert.That(brokers["msal"] is MsalRuntimeM365TokenBroker).IsTrue();
                M365BackendAvailability msal = await brokers["msal"].GetAvailabilityAsync(ct);
                await Assert.That(msal.Kind).IsEqualTo(M365AvailabilityKind.Installable);
                await Assert.That(brokers["msal"].GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
                await Assert.That((await brokers["winrt"].InstallAsync(null, ct)).Value?.Kind)
                    .IsEqualTo(M365InstallKind.NotApplicable);
                await Assert.That(brokers["msal"]).IsAssignableTo<IDisposable>();
                return;
            }

            foreach ((string name, IM365TokenBroker broker) in brokers)
            {
                await Assert.That(broker is UnsupportedM365TokenBroker).IsTrue();
                M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
                await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
                await Assert.That(state.Cause).IsEqualTo("M365 requires the Windows token broker");
                await Assert.That((await broker.ListAccountsAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That((await broker.AcquireSilentAsync("missing", ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That((await broker.SignInAsync(null, null, ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That((await broker.InstallAsync(null, ct)).Value?.Kind).IsEqualTo(M365InstallKind.NotApplicable);
            }
        }
        finally
        {
            Directory.Delete(appDirectory, recursive: true);
        }
    }
}
