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
        if (!IsTerminal(StdinDescriptor))
        {
            return false;
        }

        int foreground = TerminalForegroundProcessGroup(StdinDescriptor);
        // tcgetpgrp reports -1 when stdin has no controlling terminal: there is no foreground
        // group to read from, so treat it as non-interactive instead of polling it forever.
        return foreground <= 0 || foreground != ProcessGroup();
    }

    /// <summary>True when the descriptor is a terminal, so a write never waits on a pipe reader.</summary>
    public static bool IsTerminal(int descriptor) => IsTerminalDescriptor(descriptor) == 1;

    [LibraryImport("libc", EntryPoint = "isatty")]
    private static partial int IsTerminalDescriptor(int descriptor);

    [LibraryImport("libc", EntryPoint = "tcgetpgrp")]
    private static partial int TerminalForegroundProcessGroup(int descriptor);

    [LibraryImport("libc", EntryPoint = "getpgrp")]
    private static partial int ProcessGroup();
}
