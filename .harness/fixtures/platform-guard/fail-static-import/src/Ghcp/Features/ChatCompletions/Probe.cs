using static System.OperatingSystem;

namespace Ghcp.Features.ChatCompletions;

public static class Probe
{
    public static bool RunsOnWindows() => IsWindows();
}
