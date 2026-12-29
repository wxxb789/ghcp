using System.Text.Json;

namespace Ghcp.Features.DebugCommand;

/// <summary>The plain labelled and <c>--json</c> forms of <see cref="DebugInfo"/>.</summary>
public static class DebugCommandWriter
{
    public static void Write(DebugInfo info, bool json, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(output);

        if (json)
        {
            string text = JsonSerializer.Serialize(info, DebugInfoJsonContext.Default.DebugInfo);
            output.Write(text.Replace("\r\n", "\n", StringComparison.Ordinal));
            output.Write('\n');
            return;
        }

        output.WriteLine("ghcp debug");
        output.WriteLine();
        output.WriteLine("Version: " + info.Version);
        output.WriteLine("Runtime: ghcp " + info.Runtime.Version + " (" + info.Runtime.Rid + ")");
        output.WriteLine();
        output.WriteLine("Paths:");
        output.WriteLine("- APP_DIR: " + info.Paths.AppDirectory);
        output.WriteLine("- CONFIG_PATH: " + info.Paths.ConfigPath);
        output.WriteLine("- CREDENTIALS_PATH: " + info.Paths.CredentialsPath);
        output.WriteLine();
        output.WriteLine("Config exists: " + Yes(info.ConfigExists));
        output.WriteLine("Token exists: " + Yes(info.TokenExists));
        output.WriteLine("Credential migration pending: " + Yes(info.CredentialMigrationPending));
        output.WriteLine("Credential error: " + (info.CredentialError ?? "none"));
        output.WriteLine("GHE Domain: " + (info.GheDomain ?? "none"));
        output.WriteLine();
        output.WriteLine("M365:");
        output.WriteLine("- configured order: " + string.Join(", ", info.M365.ConfiguredOrder));
        output.WriteLine("- last serving backend: " + (info.M365.LastServingBackend ?? "none"));
        foreach (DebugInfo.M365Backend backend in info.M365.Backends)
        {
            var line = new System.Text.StringBuilder();
            line.Append("- ").Append(backend.Name)
                .Append(": availability=").Append(backend.Availability)
                .Append(", pinned=").Append(backend.PinnedVersion ?? "none")
                .Append(", install=").Append(backend.Install.Kind);
            if (backend.Install.Verified is { } verified)
            {
                line.Append("/verified=").Append(verified ? "true" : "false");
            }

            if (backend.Install.Cause is { } installCause)
            {
                line.Append(", installCause=").Append(installCause);
            }

            line.Append(", cause=").Append(backend.Cause ?? "none");
            output.WriteLine(line.ToString());
        }
    }

    internal static string Yes(bool value) => value ? "Yes" : "No";
}
