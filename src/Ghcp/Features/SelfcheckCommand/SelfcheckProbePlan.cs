using Ghcp.Platform;

namespace Ghcp.Features.SelfcheckCommand;

/// <summary>The two token probes and the seven runtime probes, in reference order.</summary>
public sealed class SelfcheckProbePlan
{
    public required Func<string, SelfcheckResult.TokenProbe> TokenProbe { get; init; }

    public required IReadOnlyList<SelfcheckProbe> RuntimeProbes { get; init; }

    public static SelfcheckProbePlan Default(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new SelfcheckProbePlan
        {
            TokenProbe = SelfcheckProbes.Token,
            RuntimeProbes =
            [
                new SelfcheckProbe("server-lifecycle-contract", SelfcheckProbes.ServerLifecycleAsync),
                new SelfcheckProbe("http-error-response-contract", SelfcheckProbes.HttpErrorResponseAsync),
                new SelfcheckProbe("protocol-payload-contract", SelfcheckProbes.ProtocolPayloadAsync),
                new SelfcheckProbe("connection-error-classification", SelfcheckProbes.ConnectionClassificationAsync),
                new SelfcheckProbe("caller-cancellation", SelfcheckProbes.CallerCancellationAsync),
                new SelfcheckProbe("dashboard-bundle-integrity", SelfcheckProbes.DashboardBundleAsync),
                new SelfcheckProbe(
                    "m365-installed-runtime-contract",
                    cancellationToken => SelfcheckProbes.M365InstalledRuntimeAsync(services, cancellationToken)),
            ],
        };
    }
}
