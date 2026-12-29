using System.Runtime.CompilerServices;
using System.Text.Json;
using Ghcp.Features.ClaudeCodeLaunchLine;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

public sealed class ClaudeCodeLaunchLineTests
{
    [Test, Timeout(10_000)]
    public Task BashLineUsesExport(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task ZshLineUsesExport(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task ShLineUsesExport(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task FishLineUsesSetGxAndAmpersand(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task PowerShellLineUsesEnvAssignments(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task CmdLineUsesSetAndSingleAmpersand(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task EnvOrderAndModelPlacementMatchReference(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task PowerShellSingleQuotesAreDoubled(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public Task CmdDoubleQuotesAreDoubled(CancellationToken ct) => AssertOracleAsync(ct);

    [Test, Timeout(10_000)]
    public async Task RawValuesStayUnquoted(CancellationToken ct)
    {
        using JsonDocument oracle = await ReadFixtureAsync("launch-oracle.json", ct);
        foreach (string name in new[] { "RawBash", "RawZsh", "RawFish", "RawSh" })
        {
            await AssertRowAsync(oracle.RootElement, name);
        }
    }

    [Test, Timeout(10_000)]
    public async Task EmptyCommandOnlyEmitsEnvBlock(CancellationToken ct)
    {
        using JsonDocument oracle = await ReadFixtureAsync("launch-oracle.json", ct);
        foreach (string name in new[] { "EmptyBash", "EmptyCmd", "EmptyFish", "EmptyPowerShell" })
        {
            await AssertRowAsync(oracle.RootElement, name);
        }
    }

    [Test, Timeout(10_000)]
    public Task CustomCommandIsAppendedUnchanged(CancellationToken ct) => AssertOracleAsync(ct);

    internal static async Task<JsonDocument> ReadFixtureAsync(string name, CancellationToken ct) => JsonDocument.Parse(
        await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ClaudeCodeLaunchLine", name), ct));

    private static async Task AssertOracleAsync(CancellationToken ct, [CallerMemberName] string name = "")
    {
        using JsonDocument oracle = await ReadFixtureAsync("launch-oracle.json", ct);
        await AssertRowAsync(oracle.RootElement, name);
    }

    private static async Task AssertRowAsync(JsonElement oracle, string name)
    {
        JsonElement row = oracle.GetProperty(name);
        var shell = Enum.Parse<CommandShell>(row.GetProperty("shell").GetString()!);
        string url = row.GetProperty("serverUrl").GetString()!;
        string model = row.GetProperty("selectedModel").GetString()!;
        string small = row.GetProperty("selectedSmallModel").GetString()!;
        string actual = row.TryGetProperty("commandToRun", out JsonElement command)
            ? ClaudeCodeLaunchLine.Build(shell, url, model, small, command.GetString()!)
            : ClaudeCodeLaunchLine.Build(shell, url, model, small);
        await Assert.That(actual).IsEqualTo(row.GetProperty("expected").GetString()).Because(name);
    }
}
