using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TokenStore = Ghcp.Features.GitHubTokenStore.GitHubTokenStore;

namespace Ghcp.Hosting;

/// <summary>The single Hosting construction point for an attached routed AccountRegistry.</summary>
public static class AccountRegistryFactory
{
    public static AccountRegistry Create(
        CompiledAccountRouting routing,
        bool routingEnabled,
        IEnumerable<AccountRuntime> runtimes,
        AccountManagementPaths paths,
        IOwnerOnlyFileStore fileStore,
        IProcessLiveness processLiveness,
        ConfigFileStore configStore,
        TokenStore tokenStore,
        Action<string>? warn = null,
        Action<CompiledAccountRouting, IReadOnlyCollection<AccountRuntime>>? applyRuntime = null,
        IReadOnlyDictionary<string, Action>? refreshCleanups = null)
    {
        IReadOnlyList<AccountRuntime> runtimeList = [.. runtimes];
        return new(
            routing,
            routingEnabled,
            runtimeList,
            paths,
            fileStore,
            processLiveness,
            configStore,
            tokenStore,
            warn,
            applyRuntime,
            refreshCleanups ?? AccountRegistry.CreateRefreshCleanups(runtimeList));
    }

    public static void AttachRouted(
        AccountRegistryAccessor accessor,
        IServiceProvider services,
        RoutedAccountStartupInput input,
        AccountManagementPaths paths,
        IOwnerOnlyFileStore fileStore,
        IProcessLiveness processLiveness,
        TokenStore tokenStore,
        ILoggerFactory loggerFactory,
        GhcpConfigFile file,
        Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(processLiveness);
        ArgumentNullException.ThrowIfNull(tokenStore);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(warn);
        AccountRuntimeTable table = services.GetRequiredService<AccountRuntimeTable>();
        var configStore = new ConfigFileStore(
            paths.ConfigPath,
            fileStore,
            warn,
            loggerFactory.CreateLogger<ConfigFileStore>(),
            file);
        accessor.Attach(Create(
            input.Routing,
            routingEnabled: true,
            table.Runtimes.Values,
            paths,
            fileStore,
            processLiveness,
            configStore,
            tokenStore,
            warn,
            applyRuntime: (routing, runtimes) => table.Configure(routing, runtimes)));
    }
}
