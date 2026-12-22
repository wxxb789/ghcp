using System.Runtime.InteropServices;

namespace Ghcp.Platform.Unix;

internal static partial class UnixTerminal
{
    private const int StdinDescriptor = 0;

    /// <summary>
    /// True when stdin is a terminal whose foreground process group is not this process. Reading
    /// or changing terminal state from a background process group raises SIGTTOU, which would
    /// suspend the proxy, so such input is treated as non-interactive.
    /// </summary>
    public static bool StdinIsBackgroundProcessGroup()
    {
        if (IsTerminal(StdinDescriptor) != 1)
        {
            return false;
        }

        int foreground = TerminalForegroundProcessGroup(StdinDescriptor);
        return foreground >= 0 && foreground != ProcessGroup();
    }

    [LibraryImport("libc", EntryPoint = "isatty")]
    private static partial int IsTerminal(int descriptor);

    [LibraryImport("libc", EntryPoint = "tcgetpgrp")]
    private static partial int TerminalForegroundProcessGroup(int descriptor);

    [LibraryImport("libc", EntryPoint = "getpgrp")]
    private static partial int ProcessGroup();
}
