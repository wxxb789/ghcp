using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class AccountHostnameRoutingTests
{
    private static readonly string[] Accounts = ["default", "a", "b"];

    private static AccountRoutingConfig OracleConfig()
    {
        using JsonDocument fixture = JsonDocument.Parse(
            File.ReadAllBytes(AccountRoutingEvidence.FixturePath("selection-oracle.json")));
        JsonElement compiled = fixture.RootElement.GetProperty("compiled");
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in compiled.GetProperty("hostnames").EnumerateObject())
        {
            hostnames[property.Name] = property.Value.GetString()!;
        }

        return new AccountRoutingConfig(
            compiled.GetProperty("baseHostname").GetString()!,
            compiled.GetProperty("defaultAccount").GetString()!,
            hostnames);
    }

    public static IEnumerable<string> OracleRowNames()
    {
        using JsonDocument fixture = JsonDocument.Parse(
            File.ReadAllBytes(AccountRoutingEvidence.FixturePath("selection-oracle.json")));
        return [.. fixture.RootElement.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("name").GetString()!)];
    }

    [Test, Timeout(10_000)]
    public async Task CompileNormalizesAndMarksOnlyGithubTargets(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "BASE.LOCALHOST.",
            " default ",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DEFAULT.LOCALHOST."] = " default ",
                ["A.LOCALHOST."] = " a ",
            });

        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(config, ["default", "a", "unused"]);

        await Assert.That(compiled.BaseHostname).IsEqualTo("base.localhost");
        await Assert.That(compiled.DefaultAccount).IsEqualTo("default");
        await Assert.That(string.Join(",", compiled.Hostnames.Keys)).IsEqualTo("default.localhost,a.localhost");
        await Assert.That(compiled.Hostnames["default.localhost"]).IsEqualTo("default");
        await Assert.That(compiled.Hostnames["a.localhost"]).IsEqualTo("a");
        await Assert.That(string.Join(",", compiled.Kinds.Keys)).IsEqualTo("default,a");
        await Assert.That(compiled.Kinds.Values.All(kind => kind == AccountTargetKind.Github)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileRejectsReservedM365AccountName(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["default.localhost"] = "default" });

        string? error = Capture(() => AccountRoutingCompiler.Compile(config, ["m365"]));

        await Assert.That(error)
            .IsEqualTo("The target name \"m365\" is reserved for the Microsoft 365 gateway and may not be used by a GitHub account.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileRejectsMissingDefaultAccount(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "x",
            new Dictionary<string, string>(StringComparer.Ordinal));

        string? error = Capture(() => AccountRoutingCompiler.Compile(config, ["a"]));

        await Assert.That(error).IsEqualTo("accountRouting selects missing default account \"x\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileRejectsHostnameForMissingAccount(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["default.localhost"] = "default",
                ["b.localhost"] = "b",
            });

        string? error = Capture(() => AccountRoutingCompiler.Compile(config, ["default"]));

        await Assert.That(error).IsEqualTo("accountRouting hostname \"b.localhost\" selects missing account \"b\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileRequiresOneDedicatedHostnameForDefaultAccount(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["a.localhost"] = "a" });

        string? error = Capture(() => AccountRoutingCompiler.Compile(config, ["default", "a"]));

        await Assert.That(error)
            .IsEqualTo("accountRouting requires exactly one dedicated hostname for account \"default\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileRejectsTwoHostnamesForOneAccount(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["default.localhost"] = "default",
                ["a.localhost"] = "a",
                ["a2.localhost"] = "a",
            });

        string? error = Capture(() => AccountRoutingCompiler.Compile(config, ["default", "a"]));

        await Assert.That(error)
            .IsEqualTo("accountRouting requires exactly one dedicated hostname for account \"a\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileAcceptsUnreferencedCredentialAccounts(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["default.localhost"] = "default",
                ["a.localhost"] = "a",
            });

        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(config, ["default", "a", "unused"]);

        await Assert.That(string.Join(",", compiled.Kinds.Keys)).IsEqualTo("default,a");
        await Assert.That(compiled.Kinds.ContainsKey("unused")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompileMarksReservedM365TargetKind(CancellationToken ct)
    {
        var config = new AccountRoutingConfig(
            "base.localhost",
            "m365",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["m365.localhost"] = "m365" });

        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(config, []);

        await Assert.That(compiled.DefaultAccount).IsEqualTo("m365");
        await Assert.That(compiled.Kinds["m365"]).IsEqualTo(AccountTargetKind.M365);
        await Assert.That(compiled.Kinds.Count).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(OracleRowNames)), Timeout(10_000)]
    public async Task ResolveMatchesRoutingOracle(string name, CancellationToken ct)
    {
        using JsonDocument fixture = JsonDocument.Parse(
            File.ReadAllBytes(AccountRoutingEvidence.FixturePath("selection-oracle.json")));
        JsonElement compiled = fixture.RootElement.GetProperty("compiled");
        CompiledAccountRouting routing = AccountRoutingCompiler.Compile(OracleConfig(), Accounts);
        await Assert.That(routing.BaseHostname).IsEqualTo(compiled.GetProperty("baseHostname").GetString()!);
        await Assert.That(routing.DefaultAccount).IsEqualTo(compiled.GetProperty("defaultAccount").GetString()!);
        await Assert.That(string.Join(",", routing.Hostnames.Keys)).IsEqualTo(
            string.Join(",", compiled.GetProperty("hostnames").EnumerateObject().Select(static property => property.Name)));
        foreach (JsonProperty kind in compiled.GetProperty("kinds").EnumerateObject())
        {
            AccountTargetKind expectedKind = kind.Value.GetString() == "m365" ? AccountTargetKind.M365 : AccountTargetKind.Github;
            await Assert.That(routing.Kinds[kind.Name]).IsEqualTo(expectedKind).Because(kind.Name);
        }

        JsonElement row = fixture.RootElement.GetProperty("rows").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name);
        string input = row.GetProperty("input").GetString()!;
        string? expected = row.GetProperty("expected").ValueKind == JsonValueKind.String
            ? row.GetProperty("expected").GetString()
            : null;
        string? delta = row.TryGetProperty("delta", out JsonElement deltaElement) ? deltaElement.GetString() : null;
        string? actual = AccountRoutingCompiler.ResolveAccountName(routing, input);

        await Assert.That(actual).IsEqualTo(expected).Because(name);
        if (delta is not null)
        {
            await Assert.That(delta).IsEqualTo("routing-idna-ascii");
            await Assert.That(expected).IsNull().Because("the ASCII fallback rejects this hostname");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string? Capture(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}
