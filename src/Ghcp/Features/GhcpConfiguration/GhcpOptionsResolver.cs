using Ghcp.Platform;
using Microsoft.Extensions.Logging;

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
        CancellationToken cancellationToken,
        ILogger? configurationLogger = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(warn);

        configurationLogger ??= new ConfigurationWarningLogger(warn);
        GhcpConfigFile file = await new ConfigFileReader(fileStore)
            .ReadAsync(configFilePath, warn, cancellationToken, configurationLogger);

        WritePendingKeysWarning(file, warn);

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
                environment),
            GitHubBaseUrl = ResolveBaseUrl(
                inputs.GitHubBaseUrl,
                "--github-base-url",
                GhcpEnvironment.GitHubBaseUrl,
                file.GitHubBaseUrl,
                "githubBaseUrl",
                GhcpApiBaseUrl.DefaultGitHubBase,
                environment),
            EditorVersionUrl = ResolveEditorVersionUrl(file, environment, warn),
            ExtraCaCertsPath = ResolveFallback(environment, GhcpEnvironment.ExtraCaCerts, file.ExtraCaCertsPath),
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
            RateLimitSeconds = ResolveInteger(inputs.RateLimitSeconds, "rate-limit", 0,
                "Rate limiting disabled.", null, 0, configurationLogger),
            IdleTimeoutSeconds = ResolveIdleTimeout(inputs.IdleTimeoutSeconds, configurationLogger),
            UpstreamTimeoutSeconds = ResolveInteger(inputs.UpstreamTimeoutSeconds, "upstream-timeout", 0,
                "Falling back to default (1800s).", null, GhcpRuntimeOptions.DefaultUpstreamTimeoutSeconds, configurationLogger),
            UpstreamQueueConcurrency = ResolveInteger(inputs.UpstreamQueueConcurrency, "upstream-queue-concurrency", 1,
                "Using default upstream queue concurrency.", file.UpstreamQueueConcurrency, GhcpRuntimeOptions.DefaultUpstreamQueueConcurrency, configurationLogger),
            UpstreamQueueMaxRetries = ResolveBoundedInteger(inputs.UpstreamQueueMaxRetries, "upstream-queue-retries", 0, 2,
                "Using default upstream queue retry count.", file.UpstreamQueueMaxRetries, GhcpRuntimeOptions.DefaultUpstreamQueueMaxRetries, configurationLogger),
            UpstreamRecoveryBudgetSeconds = ResolveBoundedInteger(inputs.UpstreamRecoveryBudgetSeconds, "upstream-recovery-budget", 1, 120,
                "Using default upstream recovery budget.", file.UpstreamRecoveryBudgetSeconds, GhcpRuntimeOptions.DefaultUpstreamRecoveryBudgetSeconds, configurationLogger),
            UpstreamQueueBaseDelaySeconds = ResolveInteger(inputs.UpstreamQueueBaseDelaySeconds, "upstream-queue-base-delay", 0,
                "Using default upstream queue base delay.", file.UpstreamQueueBaseDelaySeconds, GhcpRuntimeOptions.DefaultUpstreamQueueBaseDelaySeconds, configurationLogger),
            UpstreamQueueMaxDelaySeconds = ResolveInteger(inputs.UpstreamQueueMaxDelaySeconds, "upstream-queue-max-delay", 0,
                "Using default upstream queue max delay.", file.UpstreamQueueMaxDelaySeconds, GhcpRuntimeOptions.DefaultUpstreamQueueMaxDelaySeconds, configurationLogger),
            Wait = ResolveSwitch(inputs.Wait),
            Manual = ResolveSwitch(inputs.Manual),
            DumpFailedPayloads = ResolveDumpFailedPayloads(inputs.DumpFailedPayloads, environment),
            File = file,
        };
    }

    public static void WritePendingKeysWarning(GhcpConfigFile file, Action<string> warn)
    {
        if (file.PresentKeys.Contains("chatCompletionsUseMaxCompletionTokens", StringComparer.Ordinal))
        {
            warn("chatCompletionsUseMaxCompletionTokens is ignored: the GPT-5 token-field shim was removed (decision 16)");
        }

        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);
        if (pending.Count > 0)
        {
            warn($"config.json keys not applied yet: {string.Join(", ", pending)}");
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

    private static Sourced<int> ResolveBoundedInteger(
        string? raw,
        string option,
        int minimum,
        int maximum,
        string fallbackMessage,
        int? fileValue,
        int defaultValue,
        ILogger logger)
    {
        Sourced<long> resolved = ResolveInteger(raw, option, minimum, fallbackMessage, fileValue, defaultValue, logger, maximum);
        return new Sourced<int>((int)resolved.Value, resolved.Source);
    }

    private static Sourced<long> ResolveInteger(
        string? raw,
        string option,
        long minimum,
        string fallbackMessage,
        long? fileValue,
        long defaultValue,
        ILogger logger,
        long maximum = IntegerArguments.MaximumSafeInteger)
    {
        if (raw is not null)
        {
            if (IntegerArguments.TryParseSafe(raw, out long value) && value >= minimum && value <= maximum)
            {
                return new Sourced<long>(value, GhcpOptionSource.CommandLine);
            }

            ConfigurationWarningLogger.InvalidNumericOption(logger, option, raw, fallbackMessage);
        }

        return fileValue is { } configured
            ? new Sourced<long>(configured, GhcpOptionSource.ConfigFile)
            : new Sourced<long>(defaultValue, GhcpOptionSource.Default);
    }

    private static Sourced<int?> ResolveIdleTimeout(string? raw, ILogger logger)
    {
        if (raw is null)
        {
            return new Sourced<int?>(GhcpRuntimeOptions.DefaultIdleTimeoutSeconds, GhcpOptionSource.Default);
        }

        if (!IntegerArguments.TryParseSafe(raw, out long seconds))
        {
            ConfigurationWarningLogger.InvalidNumericOption(logger, "idle-timeout", raw, "Falling back to Kestrel default.");
            return new Sourced<int?>(null, GhcpOptionSource.Default);
        }

        if (seconds > 255)
        {
            throw new GhcpUsageException("--idle-timeout must be 255 seconds or less.");
        }

        return new Sourced<int?>((int)seconds, GhcpOptionSource.CommandLine);
    }

    private static Sourced<bool> ResolveSwitch(bool value) =>
        new(value, value ? GhcpOptionSource.CommandLine : GhcpOptionSource.Default);

    private static Sourced<bool> ResolveDumpFailedPayloads(bool cliValue, IPlatformEnvironment environment)
    {
        if (cliValue)
        {
            return new Sourced<bool>(true, GhcpOptionSource.CommandLine);
        }

        string? raw = environment.GetVariable(GhcpEnvironment.DumpFailedPayloads);
        // The reference accepts the literal "1" or a case-insensitive "true"; every other value is off.
        if (string.Equals(raw, "1", StringComparison.Ordinal)
            || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase))
        {
            return new Sourced<bool>(true, GhcpOptionSource.Environment);
        }

        return new Sourced<bool>(false, GhcpOptionSource.Default);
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
        IPlatformEnvironment environment)
    {
        if (cliValue is not null)
        {
            return new Sourced<Uri>(ParseBaseUrl(cliValue, cliLabel, usage: true), GhcpOptionSource.CommandLine);
        }

        string? environmentValue = environment.GetVariable(environmentName);
        if (environmentValue is not null)
        {
            return new Sourced<Uri>(
                ParseBaseUrl(environmentValue, environmentName, usage: true),
                GhcpOptionSource.Environment);
        }

        if (fileValue is not null)
        {
            return new Sourced<Uri>(
                ParseBaseUrl(fileValue, "config.json " + fileKey, usage: false),
                GhcpOptionSource.ConfigFile);
        }

        return new Sourced<Uri>(ParseBaseUrl(defaultValue, "default", usage: false), GhcpOptionSource.Default);
    }

    private static Uri ParseBaseUrl(string text, string label, bool usage)
    {
        bool ok = GhcpApiBaseUrl.TryCreate(text, label, out Uri? uri, out string? error);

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
