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
    /// True when stdin has hung up or errored (POLLHUP/POLLERR/POLLNVAL) or is immediately readable
    /// with zero bytes available (EOF on a detached TTY). Distinguishes real end of input from an
    /// ordinary printable key whose character happens to match a configured VEOL/VEOF slot, and still
    /// detects hangup even after tcgetattr starts failing with EIO.
    /// </summary>
    public static unsafe bool StdinIsAtEndOfInput()
    {
        var descriptor = new PollDescriptor { Descriptor = StdinDescriptor, Events = PollIn };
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

        // If tcgetattr fails on stdin (e.g., Linux returning EIO on a hung-up TTY), stdin is gone.
        if (OnMacOs)
        {
            DarwinTerminalAttributes attributes = default;
            if (GetDarwinTerminalAttributes(StdinDescriptor, &attributes) != 0)
            {
                return true;
            }
        }
        else
        {
            LinuxTerminalAttributes attributes = default;
            if (GetLinuxTerminalAttributes(StdinDescriptor, &attributes) != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a keyless reading is the terminal's end of input. .NET's stdin reader reports a
    /// zero-byte native read as the terminal's configured VEOF, VEOL or VEOL2 character, which a
    /// custom terminal setup can move anywhere, so the terminal's own control characters are the only
    /// reliable marker; any other keyless reading is an ordinary printable key.
    /// </summary>
    public static bool IsEndOfInputCharacter(char character)
    {
        if (StdinIsAtEndOfInput())
        {
            return true;
        }

        // Control characters are single bytes, and a wider character cannot be one of them.
        if (character > byte.MaxValue)
        {
            return false;
        }

        byte value = (byte)character;
        // Printable ASCII characters (>= 0x20, excluding 0x7F) typed on a live terminal must never
        // be misread as EOF just because VEOL/VEOL2 happened to be bound to a printable glyph: if
        // stdin were genuinely hung up, StdinIsAtEndOfInput() above already returned true.
        if (value is >= 0x20 and < 0x7F)
        {
            return false;
        }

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
    private static unsafe partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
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
