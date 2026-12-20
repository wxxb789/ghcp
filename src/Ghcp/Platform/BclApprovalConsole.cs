namespace Ghcp.Platform;

public sealed class BclApprovalConsole : IApprovalConsole
{
    private readonly Func<bool> _inputRedirected;
    private readonly Func<bool> _getControlCMode;
    private readonly Action<bool> _setControlCMode;
    private readonly Func<ConsoleKeyInfo> _readKey;
    private readonly TextWriter _output;

    public BclApprovalConsole()
        : this(
            static () => Console.IsInputRedirected,
            static () => Console.TreatControlCAsInput,
            static value => Console.TreatControlCAsInput = value,
            static () => Console.ReadKey(intercept: true),
            Console.Error)
    {
    }

    internal BclApprovalConsole(
        Func<bool> inputRedirected,
        Func<bool> getControlCMode,
        Action<bool> setControlCMode,
        Func<ConsoleKeyInfo> readKey,
        TextWriter output)
    {
        _inputRedirected = inputRedirected;
        _getControlCMode = getControlCMode;
        _setControlCMode = setControlCMode;
        _readKey = readKey;
        _output = output;
    }

    public IApprovalPrompt OpenPrompt()
    {
        if (_inputRedirected())
        {
            return TerminalPrompt.Closed;
        }

        try
        {
            bool previousMode = _getControlCMode();
            _setControlCMode(true);
            return new TerminalPrompt(this, previousMode);
        }
        catch (IOException)
        {
            return TerminalPrompt.Closed;
        }
    }

    private ApprovalInput ReadInput()
    {
        try
        {
            ConsoleKeyInfo key = _readKey();
            return key.Equals(default(ConsoleKeyInfo))
                ? ApprovalInput.EndOfInput
                : new ApprovalInput(ApprovalInputKind.Key, key);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            return ApprovalInput.EndOfInput;
        }
    }

    private sealed class TerminalPrompt(BclApprovalConsole? console, bool previousMode) : IApprovalPrompt
    {
        internal static readonly TerminalPrompt Closed = new(null, false);

        private int _width;

        public void Prompt(string text)
        {
            if (console is null)
            {
                return;
            }

            TextWriter output = console._output;
            if (_width != 0)
            {
                output.Write('\r');
            }

            output.Write(text);
            for (int i = text.Length; i < _width; i++)
            {
                output.Write(' ');
            }

            output.Flush();
            _width = text.Length;
        }

        public ValueTask<ApprovalInput> ReadAsync() => console is null
            ? ValueTask.FromResult(ApprovalInput.EndOfInput)
            : new ValueTask<ApprovalInput>(Task.Run(console.ReadInput));

        public void Dispose()
        {
            if (console is null)
            {
                return;
            }

            console._setControlCMode(previousMode);
            if (_width != 0)
            {
                console._output.WriteLine();
            }
        }
    }
}
