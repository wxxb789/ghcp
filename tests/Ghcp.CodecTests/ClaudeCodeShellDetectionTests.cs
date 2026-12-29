using System.Runtime.CompilerServices;
using System.Text.Json;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

public sealed class ClaudeCodeShellDetectionTests
{
    [Test, Timeout(10_000)]
    public Task NormalizesBasenameCaseAndExtension(CancellationToken ct) => AssertNormalizationAsync(ct);

    [Test, Timeout(10_000)]
    public Task NormalizesPowerShellAliases(CancellationToken ct) => AssertNormalizationAsync(ct);

    [Test, Timeout(10_000)]
    public Task UnknownAndEmptyNamesAreNotNormalized(CancellationToken ct) => AssertNormalizationAsync(ct);

    [Test, Timeout(10_000)]
    public Task PowerShellModuleEnvWinsOverHints(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task OtherPowerShellEnvWinsOverHints(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task WindowsShellHintsHaveStablePrecedence(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task WindowsFallsBackToComSpec(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task WindowsConsultsParentBeforeDefaultingToCmd(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task UnixUsesSupportedShellHintWithoutConsultingParent(CancellationToken ct) => AssertResolutionAsync(ct);

    [Test, Timeout(10_000)]
    public Task UnixRejectsUnsupportedShellsWithoutConsultingParent(CancellationToken ct) => AssertResolutionAsync(ct);

    private static async Task AssertNormalizationAsync(CancellationToken ct, [CallerMemberName] string name = "")
    {
        using JsonDocument cases = await ClaudeCodeLaunchLineTests.ReadFixtureAsync("shell-detect-cases.json", ct);
        foreach (JsonElement row in cases.RootElement.GetProperty(name).EnumerateArray())
        {
            string? raw = row.GetProperty("raw").GetString();
            string? expected = row.GetProperty("expected").GetString();
            CommandShell? normalized = CommandShellResolver.Normalize(raw);
            await Assert.That(normalized?.ToString()).IsEqualTo(expected).Because(row.GetRawText());
        }
    }

    private static async Task AssertResolutionAsync(CancellationToken ct, [CallerMemberName] string name = "")
    {
        using JsonDocument cases = await ClaudeCodeLaunchLineTests.ReadFixtureAsync("shell-detect-cases.json", ct);
        foreach (JsonElement row in cases.RootElement.GetProperty(name).EnumerateArray())
        {
            var environment = row.GetProperty("environment");
            bool parentCalled = false;
            CommandShell resolved = CommandShellResolver.Resolve(
                row.GetProperty("windows").GetBoolean(),
                key => environment.TryGetProperty(key, out JsonElement value) ? value.GetString() : null,
                () =>
                {
                    parentCalled = true;
                    return row.GetProperty("parent").GetString();
                });

            await Assert.That(resolved.ToString()).IsEqualTo(row.GetProperty("expected").GetString()).Because(row.GetRawText());
            await Assert.That(parentCalled).IsEqualTo(row.TryGetProperty("parent", out _)).Because(row.GetRawText());
        }
    }
}
