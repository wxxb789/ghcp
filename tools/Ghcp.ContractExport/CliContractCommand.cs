namespace Ghcp.ContractExport;

/// <summary>CLI wrapper for <see cref="CliContractSchemaExporter"/> (<c>[--check] [--dir &lt;path&gt;]</c>).</summary>
public static class CliContractCommand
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
                Console.Error.WriteLine("usage: Ghcp.ContractExport --cli [--check] [--dir <path>]");
                return 2;
            }
        }

        try
        {
            string root = DashboardContractCommand.FindRepoRoot();
            if (directory is null)
            {
                directory = Path.Combine(root, "contract", "cli");
            }
            else if (!Path.IsPathRooted(directory))
            {
                directory = Path.GetFullPath(directory, root);
            }

            IReadOnlyList<(string FileName, byte[] Bytes)> exported = CliContractSchemaExporter.ExportAll();
            if (!check)
            {
                Directory.CreateDirectory(directory);
                foreach ((string fileName, byte[] bytes) in exported)
                {
                    File.WriteAllBytes(Path.Combine(directory, fileName), bytes);
                    Console.Out.WriteLine(fileName);
                }

                return 0;
            }

            var drift = new List<string>();
            if (!Directory.Exists(directory))
            {
                drift.AddRange(exported.Select(static item => item.FileName));
            }
            else
            {
                foreach ((string fileName, byte[] expected) in exported)
                {
                    string path = Path.Combine(directory, fileName);
                    if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                    {
                        drift.Add(fileName);
                    }
                }

                foreach (string path in Directory.EnumerateFiles(directory))
                {
                    string name = Path.GetFileName(path);
                    if (!exported.Any(item => item.FileName == name))
                    {
                        drift.Add(name);
                    }
                }
            }

            drift.Sort(StringComparer.Ordinal);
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
}
