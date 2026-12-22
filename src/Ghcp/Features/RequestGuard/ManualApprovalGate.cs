using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ghcp.Features.RequestGuard;

public sealed partial class ManualApprovalGate(
    IApprovalConsole console, ILogger<ManualApprovalGate>? logger = null, int maxPending = 1000)
{
    private const string PromptText = "Accept incoming request?";

    private readonly Lock _sync = new();
    private readonly LinkedList<TaskCompletionSource> _pending = new();
    private readonly ILogger<ManualApprovalGate> _logger = logger ?? NullLogger<ManualApprovalGate>.Instance;
    private readonly int _maxPending = maxPending;
    private bool _promptActive;
    private bool _warnedEndOfInput;

    public async ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        await EnterAsync(cancellationToken);
        bool approved = await ConfirmAndReleaseAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!approved)
        {
            throw new ProxyErrorException(new ProxyError(ProxyErrorKind.ApprovalRejected, 403, "Request rejected"));
        }
    }

    private ValueTask EnterAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource> waiter;
        lock (_sync)
        {
            if (!_promptActive)
            {
                _promptActive = true;
                return ValueTask.CompletedTask;
            }

            if (_pending.Count >= _maxPending)
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.QueueFull, 503, "Approval queue full"));
            }

            waiter = _pending.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        return WaitForTurnAsync(waiter, cancellationToken);
    }

    private async ValueTask WaitForTurnAsync(LinkedListNode<TaskCompletionSource> waiter, CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(_ =>
        {
            lock (_sync)
            {
                if (waiter.List is null)
                {
                    return;
                }

                _pending.Remove(waiter);
            }

            waiter.Value.SetCanceled(cancellationToken);
        }, null);
        await waiter.Value.Task;
    }

    private async ValueTask<bool> ConfirmAndReleaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using IApprovalPrompt prompt = console.OpenPrompt();
            if (!prompt.Prompt(PromptText + " (Y/n)"))
            {
                // An operator can never approve a prompt that did not reach the terminal.
                return false;
            }

            bool selectedYes = true;
            while (true)
            {
                ApprovalInput input = await prompt.ReadAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (input.Kind == ApprovalInputKind.EndOfInput)
                {
                    if (!_warnedEndOfInput)
                    {
                        _warnedEndOfInput = true;
                        WarnEndOfInput(_logger);
                    }

                    return false;
                }

                ConsoleKeyInfo key = input.KeyInfo;
                if (input.Kind == ApprovalInputKind.Cancel || key.Key == ConsoleKey.Escape || key.KeyChar == '\u0003'
                    || (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0))
                {
                    return false;
                }

                if (key.Key == 0)
                {
                    // A keyless reading has no ConsoleKey value, so it is never a decision: a printable
                    // character the terminal reported without a key (or the character it was told ends
                    // input) must not approve or reject the request on its own.
                    continue;
                }

                switch (key.KeyChar)
                {
                    case 'y' or 'Y': return true;
                    case 'n' or 'N': return false;
                }

                if (key.Key == ConsoleKey.Enter)
                {
                    return selectedYes;
                }

                if (key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.UpArrow or ConsoleKey.DownArrow
                    || key.KeyChar is 'h' or 'j' or 'k' or 'l' or 'H' or 'J' or 'K' or 'L')
                {
                    selectedYes = !selectedYes;
                    if (!prompt.Prompt(selectedYes ? PromptText + " (Yes)" : PromptText + " (No)"))
                    {
                        // The operator never saw the selection the queued Enter would confirm.
                        return false;
                    }
                }
            }
        }
        finally
        {
            TaskCompletionSource? next = null;
            lock (_sync)
            {
                if (_pending.First is { } waiter)
                {
                    _pending.RemoveFirst();
                    next = waiter.Value;
                }
                else
                {
                    _promptActive = false;
                }
            }

            next?.SetResult();
        }
    }

    [LoggerMessage(EventId = 3614, Level = LogLevel.Warning, Message = "Manual approval requires interactive input. Request rejected.")]
    private static partial void WarnEndOfInput(ILogger logger);
}
