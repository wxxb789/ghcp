namespace Ghcp.Platform.Windows;

internal sealed record MsalRuntimeModule(
    nint Handle, string Path, string Version, MsalRuntimeModuleHandles? Handles = null);
