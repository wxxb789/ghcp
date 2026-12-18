using Ghcp.Platform.Windows;

namespace Ghcp.Platform;

public static class ProcessStart
{
    private static readonly IProcessStartHooks Hooks =
        OperatingSystem.IsWindows() ? new WindowsProcessStartHooks() : new NoopProcessStartHooks();

    public static void RestrictDllSearch() => Hooks.RestrictDllSearch();

    public static void RegisterResolver() => Hooks.RegisterResolver();
}
