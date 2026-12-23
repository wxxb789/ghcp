using Ghcp.Hosting;
using Ghcp.Platform;

namespace Ghcp;

public static class GhcpProgram
{
    public static async Task<int> Main(string[] args)
    {
        ProcessStart.RestrictDllSearch();
        ProcessStart.RegisterResolver();
        return await GhcpCli.InvokeAsync(args);
    }
}
