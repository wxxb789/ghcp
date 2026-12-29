namespace Ghcp.Features.SelfcheckCommand;

/// <summary>Runs the planned probes sequentially in order and aggregates their failures.</summary>
public sealed class SelfcheckCommandHandler
{
    private readonly SelfcheckProbePlan _plan;

    public SelfcheckCommandHandler(SelfcheckProbePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plan = plan;
    }

    public async Task<SelfcheckResult> RunAsync(CancellationToken cancellationToken)
    {
        var probes = new List<SelfcheckResult.TokenProbe>(SelfcheckProbes.ProbedEncodings.Count);
        foreach (string encoding in SelfcheckProbes.ProbedEncodings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            probes.Add(RunTokenProbe(encoding));
        }

        var runtimeProbes = new List<SelfcheckResult.RuntimeProbe>(_plan.RuntimeProbes.Count);
        foreach (SelfcheckProbe probe in _plan.RuntimeProbes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            runtimeProbes.Add(await RunProbeAsync(probe, cancellationToken));
        }

        int failedCount = probes.Count(static probe => !probe.Ok)
            + runtimeProbes.Count(static probe => !probe.Ok);
        return new SelfcheckResult(failedCount == 0, probes, runtimeProbes, failedCount);
    }

    private SelfcheckResult.TokenProbe RunTokenProbe(string encoding)
    {
        try
        {
            return _plan.TokenProbe(encoding);
        }
        catch (Exception exception)
        {
            return new SelfcheckResult.TokenProbe(
                encoding, false, Error: SelfcheckProbes.Bound(exception));
        }
    }

    private static async ValueTask<SelfcheckResult.RuntimeProbe> RunProbeAsync(
        SelfcheckProbe probe,
        CancellationToken cancellationToken)
    {
        try
        {
            SelfcheckResult.RuntimeProbe result = await probe.Run(cancellationToken);
            return result.Ok
                ? result
                : SelfcheckProbes.Failure(probe.Name, result.Error ?? "probe failed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return SelfcheckProbes.Failure(probe.Name, SelfcheckProbes.Bound(exception));
        }
    }
}
