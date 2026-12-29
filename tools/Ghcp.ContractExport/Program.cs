namespace Ghcp.ContractExport;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] is "--cli" or "cli"))
        {
            return CliContractCommand.Run(args[1..]);
        }

        if (args.Length > 0 && args[0] is "--dashboard" or "dashboard")
        {
            return DashboardContractCommand.Run(args[1..]);
        }

        return DashboardContractCommand.Run(args);
    }
}
