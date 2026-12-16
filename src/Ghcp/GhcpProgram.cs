using Ghcp.Hosting;

namespace Ghcp;

public static class GhcpProgram
{
    public static async Task<int> Main(string[] args) => await GhcpCli.InvokeAsync(args);
}
