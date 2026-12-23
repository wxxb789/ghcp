using Ghcp.Platform.Unix;

namespace Ghcp.Platform;

public sealed class BclApprovalConsole : IApprovalConsole
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);
    private const int MaximumDrainedKeys = 64;

    private readonly TimeProvider _timeProvider;
    private readonly Func<bool> _inputRedirected;
    private readonly Func<bool> _getControlCMode;
    private readonly Action<bool> _setControlCMode;
    private readonly Func<bool> _keyAvailable;
    private readonly Func<ConsoleKeyInfo> _readKey;
    private readonly Func<char, bool> _isEndOfInputCharacter;
    private readonly TextWriter _output;
    private readonly Func<bool> _stdinIsBackground;

    /// <summary>
    /// The real standard error: <see cref="Console.Error"/> drops a broken pipe, which would leave a
    /// prompt the operator never saw waiting for an answer, so the platform writer surfaces the
    /// failure and the approval is refused instead.
    /// </summary>
    public static TextWriter StandardError => StandardErrorTextWriter.StandardError;

    public BclApprovalConsole(TimeProvider timeProvider)
        : this(timeProvider, StandardError)
    {
    }

    public BclApprovalConsole(TimeProvider timeProvider, TextWriter output)
        : this(
            timeProvider,
            static () => Console.IsInputRedirected,
            static () => Console.TreatControlCAsInput,
            static value => Console.TreatControlCAsInput = value,
            static () => Console.KeyAvailable,
            static () => Console.ReadKey(intercept: true),
            output,
            DefaultStdinIsBackground,
            DefaultIsEndOfInputCharacter)
    {
    }

    internal BclApprovalConsole(
        TimeProvider timeProvider,
        Func<bool> inputRedirected,
        Func<bool> getControlCMode,
        Action<bool> setControlCMode,
        Func<bool> keyAvailable,
        Func<ConsoleKeyInfo> readKey,
        TextWriter output,
        Func<bool>? stdinIsBackground = null,
        Func<char, bool>? isEndOfInputCharacter = null)
    {
        _timeProvider = timeProvider;
        _inputRedirected = inputRedirected;
        _getControlCMode = getControlCMode;
        _setControlCMode = setControlCMode;
        _keyAvailable = keyAvailable;
        _readKey = readKey;
        _output = output;
        _stdinIsBackground = stdinIsBackground ?? DefaultStdinIsBackground;
        _isEndOfInputCharacter = isEndOfInputCharacter ?? DefaultIsEndOfInputCharacter;
    }

    public IApprovalPrompt OpenPrompt()
    {
        // A background process group must never touch the terminal (SIGTTOU would suspend the
        // proxy), and redirected input has no terminal state at all.
        if (_inputRedirected() || _stdinIsBackground())
        {
            return TerminalPrompt.Closed;
        }

        try
        {
            bool previousMode = _getControlCMode();
            _setControlCMode(true);
            if (DrainBufferedKeys())
            {
                // stdin hung up or flooded while draining: neither can prove the buffer is clean,
                // so the terminal is restored and the request refused instead of prompted.
                RestoreControlCMode(previousMode);
                return TerminalPrompt.EndOfInput;
            }

            return new TerminalPrompt(this, previousMode);
        }
        catch (IOException)
        {
            return TerminalPrompt.Closed;
        }
    }

    private static bool DefaultStdinIsBackground() =>
        !OperatingSystem.IsWindows() && UnixTerminal.StdinIsBackgroundProcessGroup();

    /// <summary>
    /// NUL and EOT are the markers every platform uses, and a Unix terminal reports a zero-byte read
    /// as whichever of its own VEOF, VEOL or VEOL2 characters the operator configured.
    /// </summary>
    private static bool DefaultIsEndOfInputCharacter(char character) =>
        character is '\0' or '\u0004'
        || (!OperatingSystem.IsWindows() && UnixTerminal.IsEndOfInputCharacter(character));

    /// <summary>
    /// Discards buffered keys; true when the buffer cannot be proven clean because stdin reported
    /// EOF or kept claiming keys past the bound.
    /// </summary>
    private bool DrainBufferedKeys()
    {
        try
        {
            // A key pressed after the previous prompt closed would otherwise approve this one.
            // The drain is bounded: a hung-up TTY claims a key forever and reads as EOF.
            for (int drained = 0; drained < MaximumDrainedKeys; drained++)
            {
                if (!_keyAvailable())
                {
                    return false;
                }

                // A keyless reading is the terminal's end of input; keys it ignored leave nothing to
                // consume, so only that one finding proves the buffer unclean.
                if (TryReadInput() is { Kind: ApprovalInputKind.EndOfInput })
                {
                    return true;
                }
            }

            // A flood that outlasts the bound leaves unread keys behind; opening an approvable
            // prompt over them would let stale input approve this very request.
            return _keyAvailable();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // A console that cannot report its buffered keys cannot be proven clean either: a
            // detached TTY would otherwise render an unanswerable prompt.
            return true;
        }
    }

    private void RestoreControlCMode(bool previousMode)
    {
        try
        {
            _setControlCMode(previousMode);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // The terminal may have detached together with stdin; the rejection still stands.
        }
    }

    private ApprovalInput? TryReadInput()
    {
        try
        {
            // This is the only stdin reader. Do not start ReadKey without a key ready.
            if (!_keyAvailable())
            {
                return null;
            }

            ConsoleKeyInfo key = _readKey();
            if (key.Key != 0)
            {
                return new ApprovalInput(ApprovalInputKind.Key, key);
            }

            // Unix ReadKey reports the terminal's end of input as a keyless ConsoleKeyInfo whose
            // character is the terminal's configured VEOF, VEOL or VEOL2, and every other keyless
            // reading is an ordinary printable key ('.', '=', '!') that carries no ConsoleKey value,
            // so it is never a decision: ignoring it keeps the prompt open instead of refusing a
            // request the operator never answered.
            return _isEndOfInputCharacter(key.KeyChar) ? ApprovalInput.EndOfInput : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            return ApprovalInput.EndOfInput;
        }
    }

    private sealed class TerminalPrompt(BclApprovalConsole? console, bool previousMode) : IApprovalPrompt
    {
        internal static readonly TerminalPrompt Closed = new(null, false);

        /// <summary>Opened after stdin reported EOF or an unbounded key flood while draining.</summary>
        internal static readonly TerminalPrompt EndOfInput = new(null, false);

        private bool _endOfInput;
        private int _width;

        public bool Prompt(string text)
        {
            if (console is null)
            {
                // A closed prompt renders nothing; its read path reports end of input and rejects.
                return true;
            }

            try
            {
                TextWriter output = console._output;
                // Build the full redraw line and send it in one Write call so Unix TTYs do one
                // open/write/close and Windows consoles spawn one bounded worker instead of one per pad space.
                string line = _width == 0
                    ? text
                    : text.Length < _width
                        ? "\r" + text + new string(' ', _width - text.Length)
                        : "\r" + text;
                output.Write(line);
                output.Flush();
                _width = text.Length;
                return true;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
                // The terminal detached before the operator saw the prompt: the caller must reject
                // instead of reading a decision for a prompt that was never rendered.
                return false;
            }
        }

        public async ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (console is null)
                {
                    return ApprovalInput.EndOfInput;
                }

                if (console.TryReadInput() is { } input)
                {
                    _endOfInput = input.Kind == ApprovalInputKind.EndOfInput;
                    return input;
                }

                await Task.Delay(PollInterval, console._timeProvider, cancellationToken);
            }
        }

        public void Dispose()
        {
            if (console is null)
            {
                return;
            }

            try
            {
                // Discard only buffered keys; never wait for an answer to a closed prompt. The
                // drain is bounded so sustained input during close cannot hold up the queue.
                for (int drained = 0; !_endOfInput && drained < MaximumDrainedKeys; drained++)
                {
                    if (console.TryReadInput() is not { Kind: ApprovalInputKind.Key })
                    {
                        break;
                    }
                }
            }
            finally
            {
                try
                {
                    console._setControlCMode(previousMode);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException)
                {
                    // The terminal may have detached while this prompt was open.
                }
            }

            if (_width == 0)
            {
                return;
            }

            try
            {
                console._output.WriteLine();
            }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
                // A detached terminal must not turn the teardown of a decided approval into a failure.
            }
        }
    }
}
