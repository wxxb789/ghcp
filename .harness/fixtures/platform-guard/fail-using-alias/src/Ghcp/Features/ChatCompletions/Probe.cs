using Os = System.OperatingSystem;
using RI = System.Runtime.InteropServices.RuntimeInformation;

namespace Ghcp.Features.ChatCompletions;

public static class Probe
{
    public static string Label() => Os.IsWindows() ? "windows" : RI.OSDescription;
}
