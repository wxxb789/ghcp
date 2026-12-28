using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class GhcpOptionsResolverTests
{
    [Test]
    public async Task DefaultsAreTaggedDefault(CancellationToken ct)
    {
        (GhcpOptions options, List<string> warnings) = await ResolveAsync(config: null);

        await Assert.That(options.Port.Value).IsEqualTo(4141);
        await Assert.That(options.Port.Source).IsEqualTo(GhcpOptionSource.Default);
        await Assert.That(options.Host.Value).IsEqualTo("127.0.0.1");
        await Assert.That(options.AccountType.Value).IsEqualTo("individual");
        await Assert.That(options.Verbose.Value).IsFalse();
        await Assert.That(options.UpstreamProxyMode.Value).IsEqualTo(UpstreamProxyMode.Off);
        await Assert.That(options.GitHubApiBaseUrl.Value.AbsoluteUri).IsEqualTo("https://api.github.com/");
        await Assert.That(options.GitHubBaseUrl.Value.AbsoluteUri).IsEqualTo("https://github.com/");
        await Assert.That(options.EditorVersionUrl.Value).IsEqualTo(
            "https://aur.archlinux.org/cgit/aur.git/plain/PKGBUILD?h=visual-studio-code-bin");
        await Assert.That(options.EditorVersionLocalProbe.Value).IsTrue();
        await Assert.That(options.ModelFallback.ClaudeOpus.Value).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task CliBeatsEnvironmentBeatsFileBeatsDefault(CancellationToken ct)
    {
        const string fileConfig = """{"githubApiBaseUrl":"https://file.test/"}""";

        (GhcpOptions file, _) = await ResolveAsync(fileConfig, vars: []);
        await Assert.That(file.GitHubApiBaseUrl.Value.AbsoluteUri).IsEqualTo("https://file.test/");
        await Assert.That(file.GitHubApiBaseUrl.Source).IsEqualTo(GhcpOptionSource.ConfigFile);

        (GhcpOptions environment, _) = await ResolveAsync(
            fileConfig,
            vars: [(GhcpEnvironment.GitHubApiBaseUrl, "https://env.test/")]);
        await Assert.That(environment.GitHubApiBaseUrl.Value.AbsoluteUri).IsEqualTo("https://env.test/");
        await Assert.That(environment.GitHubApiBaseUrl.Source).IsEqualTo(GhcpOptionSource.Environment);

        (GhcpOptions cli, _) = await ResolveAsync(
            fileConfig,
            vars: [(GhcpEnvironment.GitHubApiBaseUrl, "https://env.test/")],
            inputs: new GhcpOptionInputs { GitHubApiBaseUrl = "https://cli.test/" });
        await Assert.That(cli.GitHubApiBaseUrl.Value.AbsoluteUri).IsEqualTo("https://cli.test/");
        await Assert.That(cli.GitHubApiBaseUrl.Source).IsEqualTo(GhcpOptionSource.CommandLine);
    }

    [Test]
    public async Task InvalidFileBaseUrlIsRefusedAndNeverFallsBackToTheDefault(CancellationToken ct)
    {
        GhcpConfigurationException? error = null;
        try
        {
            await ResolveAsync("""{"githubApiBaseUrl":"http://example.test"}""");
        }
        catch (GhcpConfigurationException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.Contains("config.json githubApiBaseUrl", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AFileBaseUrlWithAWrongJsonTypeIsRefused(CancellationToken ct)
    {
        GhcpConfigurationException? error = null;
        try
        {
            await ResolveAsync("""{"githubBaseUrl":null}""");
        }
        catch (GhcpConfigurationException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.Contains("config.json githubBaseUrl", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task InvalidCliAndEnvironmentBaseUrlsAreUsageErrorsNamingTheSource(CancellationToken ct)
    {
        GhcpUsageException? cliError = null;
        try
        {
            await ResolveAsync(config: null, inputs: new GhcpOptionInputs { GitHubApiBaseUrl = "ftp://h" });
        }
        catch (GhcpUsageException ex)
        {
            cliError = ex;
        }

        await Assert.That(cliError).IsNotNull();
        await Assert.That(cliError!.Message.Contains("--github-api-base-url", StringComparison.Ordinal)).IsTrue();

        GhcpUsageException? envError = null;
        try
        {
            await ResolveAsync(config: null, vars: [(GhcpEnvironment.GitHubBaseUrl, "https://u:p@h/")]);
        }
        catch (GhcpUsageException ex)
        {
            envError = ex;
        }

        await Assert.That(envError).IsNotNull();
        await Assert.That(envError!.Message.Contains(GhcpEnvironment.GitHubBaseUrl, StringComparison.Ordinal)).IsTrue();
        await Assert.That(envError.Message.Contains("u:p", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task PortComesFromTheHandlerParser(CancellationToken ct)
    {
        (GhcpOptions options, _) = await ResolveAsync(config: null, inputs: new GhcpOptionInputs { Port = " 8080 " });
        await Assert.That(options.Port.Value).IsEqualTo(8080);
        await Assert.That(options.Port.Source).IsEqualTo(GhcpOptionSource.CommandLine);

        GhcpUsageException? error = null;
        try
        {
            await ResolveAsync(config: null, inputs: new GhcpOptionInputs { Port = "+80" });
        }
        catch (GhcpUsageException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).IsEqualTo("Invalid --port value \"+80\"");
    }

    [Test]
    public async Task ProxyModeFollowsCliThenEnvironmentThenOff(CancellationToken ct)
    {
        (GhcpOptions flag, _) = await ResolveAsync(config: null, inputs: new GhcpOptionInputs { ProxyEnv = true });
        await Assert.That(flag.UpstreamProxyMode.Value).IsEqualTo(UpstreamProxyMode.Environment);
        await Assert.That(flag.UpstreamProxyMode.Source).IsEqualTo(GhcpOptionSource.CommandLine);

        (GhcpOptions envOne, _) = await ResolveAsync(
            config: null,
            vars: [(GhcpEnvironment.UseEnvProxy, "1")]);
        await Assert.That(envOne.UpstreamProxyMode.Value).IsEqualTo(UpstreamProxyMode.Environment);
        await Assert.That(envOne.UpstreamProxyMode.Source).IsEqualTo(GhcpOptionSource.Environment);

        (GhcpOptions envTrue, List<string> warnings) = await ResolveAsync(
            config: null,
            vars: [(GhcpEnvironment.UseEnvProxy, "true")]);
        await Assert.That(envTrue.UpstreamProxyMode.Value).IsEqualTo(UpstreamProxyMode.Off);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains(GhcpEnvironment.UseEnvProxy, StringComparison.Ordinal)).IsTrue();

        (GhcpOptions envEmpty, List<string> emptyWarnings) = await ResolveAsync(
            config: null,
            vars: [(GhcpEnvironment.UseEnvProxy, "")]);
        await Assert.That(envEmpty.UpstreamProxyMode.Value).IsEqualTo(UpstreamProxyMode.Off);
        await Assert.That(emptyWarnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task EditorVersionUrlAndProbeFollowTheirSources(CancellationToken ct)
    {
        (GhcpOptions options, _) = await ResolveAsync(
            """{"editorVersionUrl":"https://file.test/version","editorVersionLocalProbe":false}""",
            vars: [(GhcpEnvironment.EditorVersionUrl, "https://env.test/version")]);

        await Assert.That(options.EditorVersionUrl.Value).IsEqualTo("https://env.test/version");
        await Assert.That(options.EditorVersionUrl.Source).IsEqualTo(GhcpOptionSource.Environment);
        await Assert.That(options.EditorVersionLocalProbe.Value).IsFalse();
        await Assert.That(options.EditorVersionLocalProbe.Source).IsEqualTo(GhcpOptionSource.ConfigFile);
    }

    [Test]
    public async Task ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough(CancellationToken ct)
    {
        const string config = """{"modelFallback":{"claudeOpus":"file-opus","claudeSonnet":"file-sonnet"}}""";

        (GhcpOptions file, _) = await ResolveAsync(config);
        await Assert.That(file.ModelFallback.ClaudeOpus.Value).IsEqualTo("file-opus");
        await Assert.That(file.ModelFallback.ClaudeOpus.Source).IsEqualTo(GhcpOptionSource.ConfigFile);
        await Assert.That(file.ModelFallback.ClaudeHaiku.Value).IsNull();

        (GhcpOptions emptyEnv, _) = await ResolveAsync(
            config,
            vars: [(GhcpEnvironment.ModelFallbackClaudeOpus, "")]);
        await Assert.That(emptyEnv.ModelFallback.ClaudeOpus.Value).IsEqualTo("file-opus");

        (GhcpOptions environment, _) = await ResolveAsync(
            config,
            vars: [(GhcpEnvironment.ModelFallbackClaudeOpus, "env-opus")]);
        await Assert.That(environment.ModelFallback.ClaudeOpus.Value).IsEqualTo("env-opus");
        await Assert.That(environment.ModelFallback.ClaudeOpus.Source).IsEqualTo(GhcpOptionSource.Environment);
    }

    [Test]
    public async Task LegacyFallbackRuleOnlyAppliesToDefaults(CancellationToken ct)
    {
        var catalog = new HashSet<string>(StringComparer.Ordinal) { "claude-sonnet-5" };

        (GhcpOptions options, _) = await ResolveAsync(config: null);
        ModelFallbackValues fallbacks = options.ModelFallback.Resolve(catalog);

        await Assert.That(fallbacks.ClaudeSonnet).IsEqualTo("claude-sonnet-5");
        await Assert.That(fallbacks.ClaudeOpus).IsEqualTo("claude-opus-5.5");
        await Assert.That(fallbacks.ClaudeHaiku).IsEqualTo("claude-haiku-5.5");

        (GhcpOptions configured, _) = await ResolveAsync(
            """{"modelFallback":{"claudeSonnet":"pinned"}}""");
        await Assert.That(configured.ModelFallback.Resolve(catalog).ClaudeSonnet).IsEqualTo("pinned");
    }

    [Test]
    public async Task PendingKeysWarnOnce(CancellationToken ct)
    {
        (_, List<string> warnings) = await ResolveAsync(
            """{"responsesOfficialEmulator":true,"m365":{"endpoint":"https://delve.office.com/api"}}""");

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(warnings.Any(static warning =>
            warning.Contains("responsesOfficialEmulator", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("""{"chatCompletionsUseMaxCompletionTokens":["x"]}""")]
    [Arguments("""{"chatCompletionsUseMaxCompletionTokens":[]}""")]
    [Arguments("""{"chatCompletionsUseMaxCompletionTokens":"bad"}""")]
    public async Task DeletedTokenShimKeyWarnsOnceAndIsNotPending(string config, CancellationToken ct)
    {
        (_, List<string> warnings) = await ResolveAsync(config);

        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).IsEqualTo(
            "chatCompletionsUseMaxCompletionTokens is ignored: the GPT-5 token-field shim was removed (decision 16)");
        await Assert.That(warnings[0].Contains("not applied yet", StringComparison.Ordinal)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ExtraCaCertsPathUsesEnvironmentThenFileWithoutPendingWarning(CancellationToken ct)
    {
        const string config = """{"extraCaCertsPath":"/file.pem"}""";
        (GhcpOptions file, List<string> fileWarnings) = await ResolveAsync(
            config, vars: [(GhcpEnvironment.ExtraCaCerts, "")]);
        await Assert.That(fileWarnings.Count).IsEqualTo(0);
        await Assert.That(file.ExtraCaCertsPath).IsEqualTo(new Sourced<string?>("/file.pem", GhcpOptionSource.ConfigFile));

        (GhcpOptions env, List<string> envWarnings) = await ResolveAsync(
            config, vars: [(GhcpEnvironment.ExtraCaCerts, "/env.pem")]);
        await Assert.That(envWarnings.Count).IsEqualTo(0);
        await Assert.That(env.ExtraCaCertsPath).IsEqualTo(new Sourced<string?>("/env.pem", GhcpOptionSource.Environment));
    }

    [Test]
    [Arguments("""{"extraCaCertsPath":5}""")]
    [Arguments("""{"extraCaCertsPath":""}""")]
    public async Task InvalidExtraCaCertsFieldWarnsAndFallsBackToNone(string config, CancellationToken ct)
    {
        (GhcpOptions options, List<string> warnings) = await ResolveAsync(config);
        await Assert.That(options.ExtraCaCertsPath.Value).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).Contains("extraCaCertsPath");
    }

    [Test]
    public async Task EditorVersionUrlAcceptsOffHttpsAndLoopbackHttpFromEitherSource(CancellationToken ct)
    {
        (GhcpOptions off, _) = await ResolveAsync(
            config: null,
            vars: [(GhcpEnvironment.EditorVersionUrl, "off")]);
        await Assert.That(off.EditorVersionUrl.Value).IsEqualTo("off");
        await Assert.That(off.EditorVersionUrl.Source).IsEqualTo(GhcpOptionSource.Environment);

        (GhcpOptions file, _) = await ResolveAsync(
            """{"editorVersionUrl":"http://127.0.0.1:9/PKGBUILD?h=x"}""");
        await Assert.That(file.EditorVersionUrl.Value).IsEqualTo("http://127.0.0.1:9/PKGBUILD?h=x");
        await Assert.That(file.EditorVersionUrl.Source).IsEqualTo(GhcpOptionSource.ConfigFile);

        (GhcpOptions environment, _) = await ResolveAsync(
            """{"editorVersionUrl":"https://file.test/version"}""",
            vars: [(GhcpEnvironment.EditorVersionUrl, "https://env.test/version")]);
        await Assert.That(environment.EditorVersionUrl.Value).IsEqualTo("https://env.test/version");
    }

    [Test]
    public async Task AnInvalidFileEditorVersionUrlWarnsAndUsesTheDefaultWithoutEchoingIt(CancellationToken ct)
    {
        (GhcpOptions options, List<string> warnings) = await ResolveAsync(
            """{"editorVersionUrl":"https://u:p@example.test/"}""");

        await Assert.That(options.EditorVersionUrl.Value).IsEqualTo(GhcpOptionsResolver.DefaultEditorVersionUrl);
        await Assert.That(options.EditorVersionUrl.Source).IsEqualTo(GhcpOptionSource.Default);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).IsEqualTo("config.json editorVersionUrl is invalid; using the default");
        await Assert.That(warnings[0].Contains("u:p", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments("http://example.test/")]
    [Arguments("ftp://example.test/")]
    [Arguments("not a url")]
    [Arguments("https://u:p@example.test/")]
    public async Task AnInvalidEnvironmentEditorVersionUrlExitsTwoNamingTheVariable(string value, CancellationToken ct)
    {
        GhcpUsageException? error = null;
        try
        {
            await ResolveAsync(config: null, vars: [(GhcpEnvironment.EditorVersionUrl, value)]);
        }
        catch (GhcpUsageException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.Contains(GhcpEnvironment.EditorVersionUrl, StringComparison.Ordinal)).IsTrue();
        await Assert.That(error.Message.Contains("u:p", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Message.Contains(value, StringComparison.Ordinal)).IsFalse();
    }

    private static async Task<(GhcpOptions Options, List<string> Warnings)> ResolveAsync(
        string? config,
        (string Name, string Value)[]? vars = null,
        GhcpOptionInputs? inputs = null)
    {
        using var sandbox = config is null ? ConfigSandbox.Missing() : ConfigSandbox.Text(config);
        var environment = new ConfigPlatformEnvironment();
        foreach ((string name, string value) in vars ?? [])
        {
            environment.Vars[name] = value;
        }

        var warnings = new List<string>();
        GhcpOptions options = await GhcpOptionsResolver.ResolveAsync(
            inputs ?? new GhcpOptionInputs(),
            environment,
            new PlainFileStore(),
            sandbox.ConfigPath,
            warnings.Add,
            CancellationToken.None);

        return (options, warnings);
    }
}
