using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;

namespace Ghcp.HostTests;

public sealed class StartCommandTests
{
    [Test]
    public async Task ToStringNeverCarriesTheGitHubToken()
    {
        string text = new StartCommandOptions("127.0.0.1", 4141, "secret-github-token", null).ToString();

        await Assert.That(text.Contains("127.0.0.1:4141", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("secret-github-token", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task FlagTokenWinsOverEnvironment()
    {
        bool ok = StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, "flag-token", null),
            "env-token",
            null,
            out GhcpRuntimeOptions? options,
            out _);

        await Assert.That(ok).IsTrue();
        await Assert.That(options!.GitHubToken).IsEqualTo("flag-token");
    }

    [Test]
    public async Task EnvironmentTokenIsUsedWhenTheFlagIsAbsent()
    {
        bool ok = StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, null, null),
            "env-token",
            null,
            out GhcpRuntimeOptions? options,
            out _);

        await Assert.That(ok).IsTrue();
        await Assert.That(options!.GitHubToken).IsEqualTo("env-token");
    }

    [Test]
    public async Task MissingTokenIsRejected()
    {
        bool ok = StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, null, null),
            null,
            null,
            out GhcpRuntimeOptions? options,
            out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(options).IsNull();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task PortOutsideTheValidRangeIsRejected()
    {
        await Assert.That(StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 0, "token", null), null, null, out _, out _)).IsFalse();
        await Assert.That(StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 65536, "token", null), null, null, out _, out _)).IsFalse();
    }

    [Test]
    public async Task NonLoopbackHttpApiBaseIsRejected()
    {
        bool ok = StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, "token", "http://api.github.com"),
            null,
            null,
            out _,
            out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task LoopbackHttpAndHttpsApiBasesAreAccepted()
    {
        await Assert.That(StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, "token", "http://127.0.0.1:9090"),
            null, null, out GhcpRuntimeOptions? loopback, out _)).IsTrue();
        await Assert.That(loopback!.GitHubApiBaseUrl.AbsoluteUri).IsEqualTo("http://127.0.0.1:9090/");

        await Assert.That(StartCommand.TryResolve(
            new StartCommandOptions("127.0.0.1", 4141, "token", "https://api.github.com"),
            null, null, out GhcpRuntimeOptions? https, out _)).IsTrue();
        await Assert.That(https!.GitHubApiBaseUrl.AbsoluteUri).IsEqualTo("https://api.github.com/");
    }

    [Test]
    [Arguments("0.0.0.0")]
    [Arguments("::")]
    [Arguments("192.168.1.10")]
    public async Task NonLoopbackBindPrintsTheExposureWarning(string host)
    {
        using var writer = new StringWriter();

        StartCommand.WriteExposureWarningIfNeeded(host, writer);

        string warning = writer.ToString();
        await Assert.That(warning.Contains("warning", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warning.Contains(host, StringComparison.Ordinal)).IsTrue();
        await Assert.That(warning.Contains("Copilot quota", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("127.0.0.1")]
    [Arguments("localhost")]
    [Arguments("::1")]
    public async Task LoopbackBindPrintsNoWarning(string host)
    {
        using var writer = new StringWriter();

        StartCommand.WriteExposureWarningIfNeeded(host, writer);

        await Assert.That(writer.ToString()).IsEmpty();
    }
}
