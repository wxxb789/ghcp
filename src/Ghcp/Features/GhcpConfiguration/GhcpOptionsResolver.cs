using Ghcp.Platform;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// Merges the three sources once per command: CLI &gt; environment &gt; config.json &gt; default.
/// Usage errors throw <see cref="GhcpUsageException"/> (exit 2); refused config values throw
/// <see cref="GhcpConfigurationException"/> (exit 1).
/// </summary>
public static class GhcpOptionsResolver
{
    public const string DefaultEditorVersionUrl =
        "https://aur.archlinux.org/cgit/aur.git/plain/PKGBUILD?h=visual-studio-code-bin";

    public static async Task<GhcpOptions> ResolveAsync(
        GhcpOptionInputs inputs,
        IPlatformEnvironment environment,
        IOwnerOnlyFileStore fileStore,
        string configFilePath,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(warn);

        GhcpConfigFile file = await new ConfigFileReader(fileStore)
            .ReadAsync(configFilePath, warn, cancellationToken);

        WritePendingKeysWarning(file, warn);
        WritePendingEnvironmentWarning(environment, warn);

        return new GhcpOptions
        {
            Host = ResolveHost(inputs.Host),
            Port = ResolvePort(inputs.Port),
            AccountType = inputs.AccountType is { } accountType
                ? new Sourced<string>(accountType, GhcpOptionSource.CommandLine)
                : new Sourced<string>("individual", GhcpOptionSource.Default),
            Verbose = inputs.Verbose
                ? new Sourced<bool>(true, GhcpOptionSource.CommandLine)
                : new Sourced<bool>(false, GhcpOptionSource.Default),
            UpstreamProxyMode = ResolveUpstreamProxyMode(inputs.ProxyEnv, environment, warn),
            GitHubApiBaseUrl = ResolveBaseUrl(
                inputs.GitHubApiBaseUrl,
                "--github-api-base-url",
                GhcpEnvironment.GitHubApiBaseUrl,
                file.GitHubApiBaseUrl,
                "githubApiBaseUrl",
                GhcpApiBaseUrl.Default,
                githubBase: false,
                environment),
            GitHubBaseUrl = ResolveBaseUrl(
                inputs.GitHubBaseUrl,
                "--github-base-url",
                GhcpEnvironment.GitHubBaseUrl,
                file.GitHubBaseUrl,
                "githubBaseUrl",
                GhcpApiBaseUrl.DefaultGitHubBase,
                githubBase: true,
                environment),
            EditorVersionUrl = ResolveEditorVersionUrl(file, environment, warn),
            EditorVersionLocalProbe = file.EditorVersionLocalProbe is { } probe
                ? new Sourced<bool>(probe, GhcpOptionSource.ConfigFile)
                : new Sourced<bool>(true, GhcpOptionSource.Default),
            ModelFallback = new ModelFallbackSelection
            {
                ClaudeOpus = ResolveFallback(
                    environment, GhcpEnvironment.ModelFallbackClaudeOpus, file.ModelFallback?.ClaudeOpus),
                ClaudeSonnet = ResolveFallback(
                    environment, GhcpEnvironment.ModelFallbackClaudeSonnet, file.ModelFallback?.ClaudeSonnet),
                ClaudeHaiku = ResolveFallback(
                    environment, GhcpEnvironment.ModelFallbackClaudeHaiku, file.ModelFallback?.ClaudeHaiku),
            },
            File = file,
        };
    }

    public static void WritePendingKeysWarning(GhcpConfigFile file, Action<string> warn)
    {
        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);
        if (pending.Count > 0)
        {
            warn($"config.json keys not applied yet: {string.Join(", ", pending)}");
        }
    }

    public static void WritePendingEnvironmentWarning(IPlatformEnvironment environment, Action<string> warn)
    {
        string? extraCaCerts = environment.GetVariable(GhcpEnvironment.ExtraCaCerts);
        if (!string.IsNullOrEmpty(extraCaCerts))
        {
            warn($"{GhcpEnvironment.ExtraCaCerts} is not applied yet (Goal 0004c); extra trust anchors are ignored.");
        }
    }

    private static Sourced<string> ResolveHost(string? cliValue)
    {
        if (cliValue is null)
        {
            return new Sourced<string>(GhcpRuntimeOptions.DefaultHost, GhcpOptionSource.Default);
        }

        string host = cliValue.Trim();
        if (host.Length == 0)
        {
            throw new GhcpUsageException("--host must not be empty");
        }

        return new Sourced<string>(host, GhcpOptionSource.CommandLine);
    }

    private static Sourced<int> ResolvePort(string? cliValue)
    {
        if (cliValue is null)
        {
            return new Sourced<int>(GhcpRuntimeOptions.DefaultPort, GhcpOptionSource.Default);
        }

        if (!IntegerArguments.TryParse(cliValue, 1, 65535, out int port))
        {
            throw new GhcpUsageException($"Invalid --port value \"{cliValue}\"");
        }

        return new Sourced<int>(port, GhcpOptionSource.CommandLine);
    }

    private static Sourced<UpstreamProxyMode> ResolveUpstreamProxyMode(
        bool proxyEnvFlag,
        IPlatformEnvironment environment,
        Action<string> warn)
    {
        if (proxyEnvFlag)
        {
            return new Sourced<UpstreamProxyMode>(UpstreamProxyMode.Environment, GhcpOptionSource.CommandLine);
        }

        string? raw = environment.GetVariable(GhcpEnvironment.UseEnvProxy);
        if (string.IsNullOrEmpty(raw))
        {
            return new Sourced<UpstreamProxyMode>(UpstreamProxyMode.Off, GhcpOptionSource.Default);
        }

        if (string.Equals(raw, "1", StringComparison.Ordinal))
        {
            return new Sourced<UpstreamProxyMode>(UpstreamProxyMode.Environment, GhcpOptionSource.Environment);
        }

        warn(
            $"{GhcpEnvironment.UseEnvProxy}={raw} is not recognized; expected 1. Upstream requests connect directly.");
        return new Sourced<UpstreamProxyMode>(UpstreamProxyMode.Off, GhcpOptionSource.Environment);
    }

    private static Sourced<Uri> ResolveBaseUrl(
        string? cliValue,
        string cliLabel,
        string environmentName,
        string? fileValue,
        string fileKey,
        string defaultValue,
        bool githubBase,
        IPlatformEnvironment environment)
    {
        if (cliValue is not null)
        {
            return new Sourced<Uri>(ParseBaseUrl(cliValue, cliLabel, githubBase, usage: true), GhcpOptionSource.CommandLine);
        }

        string? environmentValue = environment.GetVariable(environmentName);
        if (environmentValue is not null)
        {
            return new Sourced<Uri>(
                ParseBaseUrl(environmentValue, environmentName, githubBase, usage: true),
                GhcpOptionSource.Environment);
        }

        if (fileValue is not null)
        {
            return new Sourced<Uri>(
                ParseBaseUrl(fileValue, "config.json " + fileKey, githubBase, usage: false),
                GhcpOptionSource.ConfigFile);
        }

        return new Sourced<Uri>(ParseBaseUrl(defaultValue, "default", githubBase, usage: false), GhcpOptionSource.Default);
    }

    private static Uri ParseBaseUrl(string text, string label, bool githubBase, bool usage)
    {
        bool ok = githubBase
            ? GhcpApiBaseUrl.TryCreateGitHubBase(text, label, out Uri? uri, out string? error)
            : GhcpApiBaseUrl.TryCreate(text, label, out uri, out error);

        if (ok)
        {
            return uri!;
        }

        throw usage ? new GhcpUsageException(error!) : new GhcpConfigurationException(error!);
    }

    private static Sourced<string> ResolveEditorVersionUrl(
        GhcpConfigFile file,
        IPlatformEnvironment environment,
        Action<string> warn)
    {
        string? environmentValue = environment.GetVariable(GhcpEnvironment.EditorVersionUrl);
        if (!string.IsNullOrEmpty(environmentValue))
        {
            if (!EditorVersionUrlSetting.TryParse(environmentValue, out _, out string? error))
            {
                throw new GhcpUsageException($"{GhcpEnvironment.EditorVersionUrl}: {error}");
            }

            return new Sourced<string>(environmentValue.Trim(), GhcpOptionSource.Environment);
        }

        if (file.EditorVersionUrl is { } fileValue)
        {
            if (EditorVersionUrlSetting.TryParse(fileValue, out _, out _))
            {
                return new Sourced<string>(fileValue.Trim(), GhcpOptionSource.ConfigFile);
            }

            // A resilient key: warn (never echoing the value) and keep the default.
            warn("config.json editorVersionUrl is invalid; using the default");
        }

        return new Sourced<string>(DefaultEditorVersionUrl, GhcpOptionSource.Default);
    }

    private static Sourced<string?> ResolveFallback(
        IPlatformEnvironment environment,
        string environmentName,
        string? fileValue)
    {
        string? environmentValue = environment.GetVariable(environmentName);
        if (!string.IsNullOrEmpty(environmentValue))
        {
            return new Sourced<string?>(environmentValue, GhcpOptionSource.Environment);
        }

        if (fileValue is not null)
        {
            return new Sourced<string?>(fileValue, GhcpOptionSource.ConfigFile);
        }

        return new Sourced<string?>(null, GhcpOptionSource.Default);
    }
}
