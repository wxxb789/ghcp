using Ghcp.Hosting;
using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class GhcpCliTests
{
    [Test]
    public async Task ParserTerminationCannotCutTheThirtySecondDrain()
    {
        await Assert.That(GhcpCli.ProcessTerminationTimeout).IsGreaterThan(TimeSpan.FromSeconds(30));
    }

    [Test]
    [Arguments("start", "--bogus")]
    [Arguments("nosuchcmd")]
    [Arguments("start", "--port")]
    [Arguments("auth", "--account", "-x")]
    public async Task ParseErrorsExitTwoAndKeepTheMessageOnStderr(params string[] args)
    {
        (int exitCode, _, string error) = await InvokeAsync(args);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).IsNotEmpty();
    }

    [Test]
    [Arguments("+80")]
    [Arguments("80.0")]
    [Arguments("0x50")]
    [Arguments("0")]
    [Arguments("65536")]
    [Arguments("")]
    public async Task InvalidPortValuesExitTwoNamingTheRawValue(string raw)
    {
        (int exitCode, _, string error) = await InvokeAsync("start", "--port", raw);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).Contains("Invalid --port value \"" + raw + "\"");
    }

    [Test]
    [Arguments(" 8080 ")]
    [Arguments("1")]
    public async Task AcceptedPortValuesReachTheHandler(string raw)
    {
        (int exitCode, _, string error) = await InvokeAsync("start", "--port", raw);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("accountRouting needs Goal 0013");
    }

    [Test]
    public async Task ShortPortAliasIsAccepted()
    {
        (int exitCode, _, string error) = await InvokeAsync("start", "-p", "1");

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("accountRouting needs Goal 0013");
    }

    private static async Task<(int ExitCode, string Output, string Error)> InvokeAsync(params string[] args)
    {
        string home = Path.Combine(Path.GetTempPath(), $"ghcp-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(home, "config.json"),
                """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"x"}}""");

            var environment = new TestHostEnvironment(home, new() { ["GHCP_HOME"] = home });
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await GhcpCli.InvokeAsync(args, output, error, environment);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
