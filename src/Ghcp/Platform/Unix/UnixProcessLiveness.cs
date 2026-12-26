using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Unix;

[UnsupportedOSPlatform("windows")]
public sealed partial class UnixProcessLiveness : IProcessLiveness
{
    private const int NoSuchProcessErrno = 3;

    public ProcessLivenessResult Probe(int pid)
    {
        if (pid <= 0)
        {
            return ProcessLivenessResult.Unavailable(
                new ArgumentOutOfRangeException(nameof(pid), "Process id must be positive."));
        }

        if (PosixKill(pid, 0) == 0)
        {
            return ProcessLivenessResult.Running;
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchProcessErrno)
        {
            return ProcessLivenessResult.Exited;
        }

        return ProcessLivenessResult.Unavailable(
            new IOException($"kill({pid}, 0) failed: {new Win32Exception(error).Message} (errno {error})."));
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int PosixKill(int pid, int signal);
}
