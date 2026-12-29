namespace Ghcp.Platform;

/// <summary>The one place that reads the runtime identifier, so features never call the OS API.</summary>
public static class RuntimeIdentity
{
    public static string CurrentRid { get; } = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
}
