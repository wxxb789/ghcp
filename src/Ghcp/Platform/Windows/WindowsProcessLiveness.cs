using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsProcessLiveness : IProcessLiveness
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private const int ErrorInvalidParameter = 87;
    private const int StillActive = 259;

    public ProcessLivenessResult Probe(int pid)
    {
        if (pid <= 0)
        {
            return ProcessLivenessResult.Unavailable(
                new ArgumentOutOfRangeException(nameof(pid), "Process id must be positive."));
        }

        nint handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == ErrorInvalidParameter)
            {
                return ProcessLivenessResult.Exited;
            }

            return ProcessLivenessResult.Unavailable(
                new Win32Exception(error, $"OpenProcess({pid}) failed."));
        }

        try
        {
            if (!GetExitCodeProcess(handle, out uint exitCode))
            {
                int error = Marshal.GetLastPInvokeError();
                return ProcessLivenessResult.Unavailable(
                    new Win32Exception(error, $"GetExitCodeProcess({pid}) failed."));
            }

            return exitCode == StillActive
                ? ProcessLivenessResult.Running
                : ProcessLivenessResult.Exited;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
