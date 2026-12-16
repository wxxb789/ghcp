using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ghcp.HostTests.Platform;

/// <summary>OS-specific child-process console and shutdown-signal operations for HostTests.</summary>
public static class HostSignals
{
    private const int SigTerm = 15;
    private const uint CtrlCEvent = 0;

    public static string ProductExecutablePath =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ghcp.exe" : "ghcp");

    public static bool PrepareConsole()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        FreeConsole();
        if (!AllocConsole())
        {
            throw new InvalidOperationException("AllocConsole failed");
        }

        // Clear any inherited Ctrl+C ignore flag before the child is spawned.
        SetConsoleCtrlHandler(IntPtr.Zero, add: false);
        return true;
    }

    public static void IgnoreCtrlCInTestProcess()
    {
        if (OperatingSystem.IsWindows())
        {
            SetConsoleCtrlHandler(IntPtr.Zero, add: true);
        }
    }

    public static bool SendShutdownSignal(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return OperatingSystem.IsWindows()
            ? GenerateConsoleCtrlEvent(CtrlCEvent, 0)
            : kill(process.Id, SigTerm) == 0;
    }

    public static void ReleaseConsole(bool allocated)
    {
        if (allocated && OperatingSystem.IsWindows())
        {
            SetConsoleCtrlHandler(IntPtr.Zero, add: false);
            FreeConsole();
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
}
