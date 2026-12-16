using Ghcp.Features.StartCommand;

namespace Ghcp;

public static class GhcpProgram
{
    public static async Task<int> Main(string[] args) => await GhcpCli.InvokeAsync(args);
}
