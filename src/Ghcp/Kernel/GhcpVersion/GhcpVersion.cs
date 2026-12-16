namespace Ghcp.Kernel.GhcpVersion;

/// <summary>The informational version printed by the startup banner and /health.</summary>
public static class GhcpVersion
{
    public static string Informational { get; } = Resolve();

    private static string Resolve()
    {
        object? attribute = typeof(GhcpVersion).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .FirstOrDefault();

        return attribute is System.Reflection.AssemblyInformationalVersionAttribute informational
            ? informational.InformationalVersion
            : "unknown";
    }
}
