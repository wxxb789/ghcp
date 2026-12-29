using Ghcp.Features.DashboardContract;

namespace Ghcp.ContractExport;

/// <summary>CLI wrapper for <see cref="DashboardContractSchemaWriter"/> (<c>[--check] [--dir &lt;path&gt;]</c>).</summary>
public static class DashboardContractCommand
{
    public static int Run(string[] args)
    {
        bool check = false;
        string? directory = null;
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (string.Equals(argument, "--check", StringComparison.Ordinal) && !check)
            {
                check = true;
            }
            else if (string.Equals(argument, "--dir", StringComparison.Ordinal)
                && directory is null
                && index + 1 < args.Length
                && !string.IsNullOrWhiteSpace(args[index + 1]))
            {
                index++;
                directory = args[index];
            }
            else
            {
                Console.Error.WriteLine("usage: Ghcp.ContractExport [--check] [--dir <path>]");
                return 2;
            }
        }

        try
        {
            string root = FindRepoRoot();
            if (directory is null)
            {
                directory = Path.Combine(root, "contract", "dashboard");
            }
            else if (!Path.IsPathRooted(directory))
            {
                directory = Path.GetFullPath(directory, root);
            }

            if (!check)
            {
                IReadOnlyList<string> written = DashboardContractSchemaWriter.WriteAll(root, directory!);
                foreach (string file in written)
                {
                    Console.Out.WriteLine(file);
                }

                return 0;
            }

            IReadOnlyList<string> drift = DashboardContractSchemaWriter.Check(directory);
            foreach (string path in drift)
            {
                Console.Out.WriteLine(path);
            }

            return drift.Count == 0 ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Ghcp.ContractExport: " + exception.Message);
            return 1;
        }
    }

    internal static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            DirectoryInfo? directory = new(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Repository root (Ghcp.slnx) was not found above the tool or current directory.");
    }
}
