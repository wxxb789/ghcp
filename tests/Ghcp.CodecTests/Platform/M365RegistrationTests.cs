using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests.Platform;

public sealed class M365RegistrationTests
{
    [Test, Timeout(10_000)]
    public async Task RegistersNamedBackendsAndUnsupportedValuesOnEveryPlatform(CancellationToken ct)
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services);
        await using ServiceProvider provider = services.BuildServiceProvider();
        Dictionary<string, IM365TokenBroker> brokers = provider.GetServices<IM365TokenBroker>().ToDictionary(
            broker => broker.Name, StringComparer.Ordinal);
        await Assert.That(brokers.Keys.Order(StringComparer.Ordinal).SequenceEqual(["msal", "winrt"])).IsTrue();

        foreach ((string name, IM365TokenBroker broker) in brokers)
        {
            if (OperatingSystem.IsWindows() && name == "winrt")
            {
                await Assert.That(broker is WinRtM365TokenBroker).IsTrue();
                continue;
            }

            await Assert.That(broker is UnsupportedM365TokenBroker).IsTrue();
            M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
            await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
            await Assert.That(state.Cause).IsEqualTo(OperatingSystem.IsWindows()
                ? "msal backend not built (Goal 0019a)" : "M365 requires the Windows token broker");
            await Assert.That((await broker.ListAccountsAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That((await broker.AcquireSilentAsync("missing", ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That((await broker.SignInAsync(null, null, ct)).Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That((await broker.InstallAsync(ct)).Value?.Kind).IsEqualTo(M365InstallKind.NotApplicable);
        }
    }
}
