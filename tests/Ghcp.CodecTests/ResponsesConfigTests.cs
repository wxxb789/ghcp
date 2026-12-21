using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class ResponsesConfigTests
{
    private static async Task<(GhcpConfigFile File, List<string> Warnings)> ReadAsync(string? text)
    {
        using var sandbox = ConfigSandbox.Text(text);
        var warnings = new List<string>();
        GhcpConfigFile file = await new ConfigFileReader(new PlainFileStore())
            .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
        return (file, warnings);
    }

    [Test, Timeout(10_000)]
    public async Task UseFunctionApplyPatchIsRegisteredForGoal0008AndApplied(CancellationToken ct)
    {
        GhcpConfigKey key = GhcpConfigKeyRegistry.Find("useFunctionApplyPatch")!;
        await Assert.That(key.OwnerGoal).IsEqualTo("0008");
        await Assert.That(key.AppliedInThisBuild).IsTrue();
        await Assert.That(new GhcpRuntimeOptions
        {
            GitHubToken = "t",
            GitHubApiBaseUrl = new Uri("https://api.github.com/"),
        }.UseFunctionApplyPatch).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AbsentKeyResolvesToDefaultOn(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(null);
        await Assert.That(file.UseFunctionApplyPatch).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.EffectiveUseFunctionApplyPatch).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TrueAndFalseResolveDirectly(CancellationToken ct)
    {
        (GhcpConfigFile on, List<string> onWarnings) = await ReadAsync("""{"useFunctionApplyPatch":true}""");
        (GhcpConfigFile off, List<string> offWarnings) = await ReadAsync("""{"useFunctionApplyPatch":false}""");
        await Assert.That(on.UseFunctionApplyPatch).IsTrue();
        await Assert.That(off.UseFunctionApplyPatch).IsFalse();
        await Assert.That(onWarnings.Count).IsEqualTo(0);
        await Assert.That(offWarnings.Count).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidBooleanWarnsAndFallsBackToDefaultOn(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync("""{"useFunctionApplyPatch":"false"}""");
        await Assert.That(file.UseFunctionApplyPatch).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("useFunctionApplyPatch: expected a boolean", StringComparison.Ordinal)).IsTrue();
        await Assert.That(file.EffectiveUseFunctionApplyPatch).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
