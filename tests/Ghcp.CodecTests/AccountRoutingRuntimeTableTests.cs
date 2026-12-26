using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class AccountRoutingRuntimeTableTests
{
    private static readonly CompiledAccountRouting Routing = AccountRoutingCompiler.Compile(
        new AccountRoutingConfig(
            "base.localhost",
            "default",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["default.localhost"] = "default",
                ["a.localhost"] = "a",
            }),
        ["default", "a"]);

    private static AccountRuntime Runtime(string name) => new()
    {
        Name = name,
        TargetKind = AccountTargetKind.Github,
        GitHubToken = "ghu_test",
        GitHubApiBaseUrl = new Uri("https://api.test/"),
        Bearer = null!,
        Catalog = null!,
        Queue = null!,
        Dispatcher = null!,
        Guard = null!,
    };

    [Test, Timeout(10_000)]
    public async Task ConfigureRejectsEmptyRuntimes(CancellationToken ct)
    {
        var table = new AccountRuntimeTable();

        string? error = Capture(() => table.Configure(Routing, []));

        await Assert.That(error).IsEqualTo("At least one account runtime is required.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigureRejectsMissingDefaultRuntime(CancellationToken ct)
    {
        var table = new AccountRuntimeTable();

        string? error = Capture(() => table.Configure(Routing, [Runtime("a")]));

        await Assert.That(error).IsEqualTo("No runtime exists for default account \"default\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigureRejectsMissingHostnameRuntime(CancellationToken ct)
    {
        var table = new AccountRuntimeTable();

        string? error = Capture(() => table.Configure(Routing, [Runtime("default")]));

        await Assert.That(error).IsEqualTo("No runtime exists for account \"a\".");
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
