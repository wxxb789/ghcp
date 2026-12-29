using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.DashboardShell;

/// <summary>
/// Registers the four exact Dashboard UI routes (0017a): the shell and three fixed assets. No wildcard:
/// any other <c>/dashboard/*</c> path falls through to the existing 404. Every route runs the 0016a guard.
/// </summary>
public static class DashboardShellEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/dashboard", WriteShell)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapGet(DashboardAssetIndex.AppScriptPath, WriteAppScript)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapGet(DashboardAssetIndex.AppStylePath, WriteAppStyle)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
        endpoints.MapGet(DashboardAssetIndex.ThemeInitPath, WriteThemeInit)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static Task WriteShell(HttpContext context, DashboardShellHandler handler) =>
        handler.WriteShellAsync(context);

    private static Task WriteAppScript(HttpContext context, DashboardShellHandler handler) =>
        handler.WriteAssetAsync(context, DashboardAssetIndex.AppScriptPath);

    private static Task WriteAppStyle(HttpContext context, DashboardShellHandler handler) =>
        handler.WriteAssetAsync(context, DashboardAssetIndex.AppStylePath);

    private static Task WriteThemeInit(HttpContext context, DashboardShellHandler handler) =>
        handler.WriteAssetAsync(context, DashboardAssetIndex.ThemeInitPath);
}
