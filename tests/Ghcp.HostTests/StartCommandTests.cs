using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;

namespace Ghcp.HostTests;

public sealed class StartCommandTests
{
    [Test]
    public async Task ToStringNeverCarriesTheGitHubToken()
    {
        string text = new StartCommandOptions("127.0.0.1", "4141", "secret-github-token", null).ToString();

        await Assert.That(text.Contains("127.0.0.1:4141", StringComparison.Ordinal)).IsTrue();
        await Assert.That(text.Contains("secret-github-token", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments(" 8080 ", 8080)]
    [Arguments("1", 1)]
    [Arguments("65535", 65535)]
    public async Task PortParserAcceptsTrimmedDigitsInRange(string raw, int expected)
    {
        await Assert.That(IntegerArguments.TryParse(raw, 1, 65535, out int port)).IsTrue();
        await Assert.That(port).IsEqualTo(expected);
    }

    [Test]
    [Arguments("+80")]
    [Arguments("80.0")]
    [Arguments("0x50")]
    [Arguments("0")]
    [Arguments("65536")]
    [Arguments("")]
    [Arguments("-1")]
    [Arguments("  ")]
    public async Task PortParserRejectsEverythingElse(string raw)
    {
        await Assert.That(IntegerArguments.TryParse(raw, 1, 65535, out _)).IsFalse();
    }

    [Test]
    public async Task NonLoopbackHttpApiBaseIsRejected()
    {
        bool ok = GhcpApiBaseUrl.TryCreate("http://api.github.com", "--github-api-base-url", out _, out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Contains("--github-api-base-url", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task LoopbackHttpAndHttpsApiBasesAreAccepted()
    {
        await Assert.That(GhcpApiBaseUrl.TryCreate(
            "http://127.0.0.1:9090", "label", out Uri? loopback, out _)).IsTrue();
        await Assert.That(loopback!.AbsoluteUri).IsEqualTo("http://127.0.0.1:9090/");

        await Assert.That(GhcpApiBaseUrl.TryCreate(
            "https://api.github.com", "label", out Uri? https, out _)).IsTrue();
        await Assert.That(https!.AbsoluteUri).IsEqualTo("https://api.github.com/");
    }

    [Test]
    public async Task UserInfoIsNeverEchoedInTheErrorMessage()
    {
        bool ok = GhcpApiBaseUrl.TryCreate(
            "https://user:secret@api.github.com", "config.json githubApiBaseUrl", out _, out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(error!.Contains("secret", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Contains("user:secret", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Contains("config.json githubApiBaseUrl", StringComparison.Ordinal)).IsTrue();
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
