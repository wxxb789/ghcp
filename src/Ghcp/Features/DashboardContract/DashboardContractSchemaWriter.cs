namespace Ghcp.Features.DashboardContract;

/// <summary>Writes or byte-compares the ten dashboard contract schema snapshots.</summary>
public static class DashboardContractSchemaWriter
{
    public static IReadOnlyList<string> WriteAll(string root, string contractDir)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractDir);
        string directory = ResolveDirectory(root, contractDir);
        Directory.CreateDirectory(directory);
        Dictionary<string, byte[]> exported = DashboardContractSchemaExporter.ExportAll()
            .ToDictionary(static item => item.FileName, static item => item.Bytes, StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(directory).OrderBy(static path => path, StringComparer.Ordinal))
        {
            if (!exported.ContainsKey(Path.GetFileName(path)))
            {
                File.Delete(path);
            }
        }

        var written = new List<string>(exported.Count);
        foreach (DashboardContractEntry entry in DashboardContractCatalog.Entries)
        {
            File.WriteAllBytes(Path.Combine(directory, entry.FileName), exported[entry.FileName]);
            written.Add(entry.FileName);
        }

        return written;
    }

    public static IReadOnlyList<string> Check(string contractDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contractDir);
        string directory = Path.GetFullPath(contractDir);
        Dictionary<string, byte[]> exported = DashboardContractSchemaExporter.ExportAll()
            .ToDictionary(static item => item.FileName, static item => item.Bytes, StringComparer.Ordinal);
        var drift = new List<string>();
        if (Directory.Exists(directory))
        {
            foreach ((string fileName, byte[] expected) in exported)
            {
                string path = Path.Combine(directory, fileName);
                if (!File.Exists(path))
                {
                    drift.Add(fileName);
                    continue;
                }

                byte[] actual = File.ReadAllBytes(path);
                if (!actual.AsSpan().SequenceEqual(expected))
                {
                    drift.Add(fileName);
                }
            }

            foreach (string path in Directory.EnumerateFiles(directory))
            {
                string name = Path.GetFileName(path);
                if (!exported.ContainsKey(name))
                {
                    drift.Add(name);
                }
            }
        }
        else
        {
            drift.AddRange(exported.Keys);
        }

        drift.Sort(StringComparer.Ordinal);
        return drift;
    }

    private static string ResolveDirectory(string root, string contractDir) =>
        Path.IsPathRooted(contractDir)
            ? Path.GetFullPath(contractDir)
            : Path.GetFullPath(contractDir, root);
}
