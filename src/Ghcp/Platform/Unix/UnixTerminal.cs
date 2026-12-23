using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Unix;

internal static partial class UnixTerminal
{
    private const int StdinDescriptor = 0;

    // struct termios holds four flag words and then NCCS control characters. Both the flag width
    // (32-bit on Linux, 64-bit on Darwin) and NCCS (32 on Linux, 20 on Darwin) differ, so each
    // layout is declared in full. VEOF, VEOL and VEOL2 index into that array.
    private const int EndOfInput = 4;
    private const int EndOfLine = 11;
    private const int EndOfLine2 = 16;
    private const int DarwinEndOfInput = 0;
    private const int DarwinEndOfLine = 1;
    private const int DarwinEndOfLine2 = 2;
    private const byte DarwinDisabled = 0xFF;
    private const short PollIn = 0x0001;
    private const short PollError = 0x0008;
    private const short PollHangUp = 0x0010;
    private const short PollInvalid = 0x0020;
    private const int Interrupted = 4;
    private const int NotATerminalLinux = 25;
    private const int NotATerminalMacOs = 25;
    private const int NoDeviceMacOs = 19;
    private const int NotSupportedMacOs = 45;
    private const int OperationNotSupportedMacOs = 102;

    private static readonly bool OnMacOs = OperatingSystem.IsMacOS();

    static unsafe UnixTerminal()
    {
        // tcgetattr writes the whole native structure, so a declared layout has to match it exactly.
        Debug.Assert(sizeof(LinuxTerminalAttributes) == 60, "Linux struct termios must stay 60 bytes");
        Debug.Assert(sizeof(DarwinTerminalAttributes) == 72, "Darwin struct termios must stay 72 bytes");
    }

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

    /// <summary>
    /// True when a real terminal stdin has hung up or errored (POLLHUP/POLLERR/POLLNVAL) or its
    /// termios query fails with an I/O error (such as Linux EIO on a detached TTY). Returns false
    /// when stdin is not a terminal at all (ENOTTY), such as redirected test processes.
    /// </summary>
    public static unsafe bool StdinIsAtEndOfInput()
    {
        // Do NOT gate on isatty(0): glibc implements isatty() via tcgetattr(), which returns EIO
        // on a hung-up Linux TTY and would misclassify a hung-up terminal as "not a terminal"!
        // Instead, query tcgetattr directly: only ENOTTY means stdin is not a terminal at all;
        // any other tcgetattr error (such as EIO on a hung-up/revoked TTY) means EOF.
        if (OnMacOs)
        {
            DarwinTerminalAttributes attributes = default;
            if (GetDarwinTerminalAttributes(StdinDescriptor, &attributes) != 0)
            {
                // On Darwin/XNU, non-TTY fds (sockets, non-TTY char devices) may report EOPNOTSUPP
                // (102), ENOTSUP (45), or ENODEV (19) in addition to ENOTTY (25); only real TTY
                // hangup errors (EIO/ENXIO/EBADF) are EOF.
                int error = Marshal.GetLastPInvokeError();
                return error is not (NotATerminalMacOs or NoDeviceMacOs or NotSupportedMacOs or OperationNotSupportedMacOs);
            }
        }
        else
        {
            LinuxTerminalAttributes attributes = default;
            if (GetLinuxTerminalAttributes(StdinDescriptor, &attributes) != 0)
            {
                return Marshal.GetLastPInvokeError() != NotATerminalLinux;
            }
        }

        var descriptor = new TerminalPollDescriptor { Descriptor = StdinDescriptor, Events = PollIn };
        int ready;
        do
        {
            ready = Poll(&descriptor, 1, 0);
        }
        while (ready < 0 && Marshal.GetLastPInvokeError() == Interrupted);

        if (ready < 0)
        {
            return true;
        }

        if ((descriptor.Revents & (PollHangUp | PollError | PollInvalid)) != 0)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// True when a keyless reading is the terminal's end of input. .NET's stdin reader reports a
    /// zero-byte native read as the terminal's configured VEOF, VEOL or VEOL2 control character.
    /// Printable keys (ASCII or non-ASCII) on a live terminal are never treated as EOF; a hung-up
    /// TTY is caught directly via <see cref="StdinIsAtEndOfInput"/>.
    /// </summary>
    public static bool IsEndOfInputCharacter(char character)
    {
        if (StdinIsAtEndOfInput())
        {
            return true;
        }

        // Only ASCII C0 control characters (0x00..0x1F) and DEL (0x7F) can represent a live-TTY
        // control-character EOF marker; printable ASCII and non-ASCII Unicode characters (such as
        // UTF-8 'é' U+00E9) on a live terminal must never be compared against raw termios bytes.
        if (character >= 0x20 && character != 0x7F)
        {
            return false;
        }

        byte value = (byte)character;
        return OnMacOs ? IsDarwinEndOfInput(value) : IsLinuxEndOfInput(value);
    }

    private static unsafe bool IsLinuxEndOfInput(byte character)
    {
        LinuxTerminalAttributes attributes = default;
        if (GetLinuxTerminalAttributes(StdinDescriptor, &attributes) != 0)
        {
            // No terminal to ask: the caller keeps its own default markers.
            return false;
        }

        return attributes.MatchesControlCharacter(EndOfInput, character)
            || attributes.MatchesControlCharacter(EndOfLine, character)
            || attributes.MatchesControlCharacter(EndOfLine2, character);
    }

    private static unsafe bool IsDarwinEndOfInput(byte character)
    {
        // _POSIX_VDISABLE on Darwin is 0xFF: a disabled c_cc slot must never match 0xFF ('ÿ').
        if (character == DarwinDisabled)
        {
            return false;
        }

        DarwinTerminalAttributes attributes = default;
        if (GetDarwinTerminalAttributes(StdinDescriptor, &attributes) != 0)
        {
            return false;
        }

        return attributes.MatchesControlCharacter(DarwinEndOfInput, character)
            || attributes.MatchesControlCharacter(DarwinEndOfLine, character)
            || attributes.MatchesControlCharacter(DarwinEndOfLine2, character);
    }

    [LibraryImport("libc", EntryPoint = "isatty")]
    private static partial int IsTerminalDescriptor(int descriptor);

    [LibraryImport("libc", EntryPoint = "tcgetpgrp")]
    private static partial int TerminalForegroundProcessGroup(int descriptor);

    [LibraryImport("libc", EntryPoint = "getpgrp")]
    private static partial int ProcessGroup();

    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static unsafe partial int GetLinuxTerminalAttributes(int descriptor, LinuxTerminalAttributes* attributes);

    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static unsafe partial int GetDarwinTerminalAttributes(int descriptor, DarwinTerminalAttributes* attributes);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static unsafe partial int Poll(TerminalPollDescriptor* descriptors, nuint count, int timeoutMilliseconds);

    [StructLayout(LayoutKind.Sequential)]
    private struct TerminalPollDescriptor
    {
        public int Descriptor;

        public short Events;

        public short Revents;
    }

    /// <summary>Linux struct termios: four 32-bit flag words, c_line, c_cc[32], c_ispeed, c_ospeed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct LinuxTerminalAttributes
    {
        private readonly uint _inputFlags;
        private readonly uint _outputFlags;
        private readonly uint _controlFlags;
        private readonly uint _localFlags;
        private readonly byte _lineDiscipline;
        private fixed byte ControlCharacters[32];
        private readonly uint _inputSpeed;
        private readonly uint _outputSpeed;

        /// <summary>A fixed buffer is only readable from inside its own type.</summary>
        public bool MatchesControlCharacter(int index, byte value) => ControlCharacters[index] == value;
    }

    /// <summary>Darwin struct termios: four 64-bit flag words, c_cc[20], c_ispeed, c_ospeed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DarwinTerminalAttributes
    {
        private readonly nuint _inputFlags;
        private readonly nuint _outputFlags;
        private readonly nuint _controlFlags;
        private readonly nuint _localFlags;
        private fixed byte ControlCharacters[20];
        private readonly nuint _inputSpeed;
        private readonly nuint _outputSpeed;

        /// <summary>A fixed buffer is only readable from inside its own type.</summary>
        public bool MatchesControlCharacter(int index, byte value) => ControlCharacters[index] == value;
    }
}
