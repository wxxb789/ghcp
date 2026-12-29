using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

public sealed class StartupBannerTests
{
    private static readonly ModelFallbackValues Fallbacks =
        new("claude-opus-5.5", "claude-sonnet-5.5", "claude-haiku-5.5");

    private static StartupBannerInput Input => new(
        "1.2.3",
        "default",
        "https://api.githubcopilot.com",
        "http://127.0.0.1:4141/dashboard",
        "http://127.0.0.1:4141",
        Fallbacks);

    [Test]
    public async Task ColouredBannerMatchesConsolaBytes()
    {
        string expected =
            "ghcp v1.2.3\n"
            + "\n"
            + "  \u001b[2mAccount     \u001b[22mdefault\n"
            + "  \u001b[2mEndpoint    \u001b[22mhttps://api.githubcopilot.com\n"
            + "  \u001b[2mDashboard   \u001b[22mhttp://127.0.0.1:4141/dashboard\n"
            + "  \u001b[2mLocal Proxy \u001b[22m\u001b[36mhttp://127.0.0.1:4141\u001b[39m\n"
            + "\n"
            + "  \u001b[1mFallbacks\u001b[22m\n"
            + "    \u001b[2mclaude-opus-*\u001b[22m    -> claude-opus-5.5\n"
            + "    \u001b[2mclaude-sonnet-*\u001b[22m  -> claude-sonnet-5.5\n"
            + "    \u001b[2mclaude-haiku-*\u001b[22m   -> claude-haiku-5.5";

        await Assert.That(StartupBanner.Render(Input, color: true)).IsEqualTo(expected);
    }

    [Test]
    public async Task PlainBannerHasTheSamePaddingWithoutSgrCodes()
    {
        string expected =
            "ghcp v1.2.3\n"
            + "\n"
            + "  Account     default\n"
            + "  Endpoint    https://api.githubcopilot.com\n"
            + "  Dashboard   http://127.0.0.1:4141/dashboard\n"
            + "  Local Proxy http://127.0.0.1:4141\n"
            + "\n"
            + "  Fallbacks\n"
            + "    claude-opus-*    -> claude-opus-5.5\n"
            + "    claude-sonnet-*  -> claude-sonnet-5.5\n"
            + "    claude-haiku-*   -> claude-haiku-5.5";

        string rendered = StartupBanner.Render(Input, color: false);

        await Assert.That(rendered).IsEqualTo(expected);
        await Assert.That(rendered.Contains('\u001b')).IsFalse();
    }

    [Test]
    public async Task WriteAddsOneTrailingNewline()
    {
        using var writer = new StringWriter();

        StartupBanner.Write(writer, Input, color: false);

        await Assert.That(writer.ToString().EndsWith("claude-haiku-5.5\n", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("NO_COLOR", "", false)]
    [Arguments("NO_COLOR", "1", false)]
    [Arguments("FORCE_COLOR", "", true)]
    [Arguments("FORCE_COLOR", "3", true)]
    public async Task NoColorAndForceColorDecide(string name, string value, bool expected)
    {
        var environment = new ConfigPlatformEnvironment();
        environment.Vars[name] = value;

        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, [])).IsEqualTo(expected);
    }

    [Test]
    public async Task WindowsWithoutDumbTermIsColoured()
    {
        var environment = new ConfigPlatformEnvironment { IsWindowsHost = true };

        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, [])).IsTrue();

        environment.Vars["TERM"] = "dumb";
        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, [])).IsFalse();
    }

    [Test]
    public async Task TerminalNeedsATtyAndATerm()
    {
        var plain = new ConfigPlatformEnvironment { IsStandardOutputTerminal = true };
        await Assert.That(ConsoleColorSupport.IsColorSupported(plain, [])).IsFalse();

        plain.Vars["TERM"] = "xterm-256color";
        await Assert.That(ConsoleColorSupport.IsColorSupported(plain, [])).IsTrue();

        var redirected = new ConfigPlatformEnvironment { IsStandardOutputTerminal = false };
        redirected.Vars["TERM"] = "xterm-256color";
        await Assert.That(ConsoleColorSupport.IsColorSupported(redirected, [])).IsFalse();
    }

    [Test]
    public async Task RecognizedCiIsColoured()
    {
        var environment = new ConfigPlatformEnvironment();
        environment.Vars["CI"] = "true";
        environment.Vars["GITHUB_ACTIONS"] = "true";

        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, [])).IsTrue();

        environment.Vars.Remove("GITHUB_ACTIONS");
        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, [])).IsFalse();
    }

    [Test]
    public async Task NoColorArgumentDisablesEvenWithForceColor()
    {
        var environment = new ConfigPlatformEnvironment();
        environment.Vars["FORCE_COLOR"] = "1";

        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, ["--no-color"])).IsFalse();
        await Assert.That(ConsoleColorSupport.IsColorSupported(environment, ["--color"])).IsTrue();
    }
}
