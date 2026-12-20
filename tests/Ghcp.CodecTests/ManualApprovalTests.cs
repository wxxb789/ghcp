using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Ghcp.Features.RequestGuard;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class ManualApprovalTests
{
    private const string Initial = "Accept incoming request? (Y/n)";
    private const string Yes = "Accept incoming request? (Yes)";
    private const string No = "Accept incoming request? (No)";

    [Test, Timeout(10_000)]
    [Arguments("yes", "y", "")]
    [Arguments("capital-yes", "Y", "")]
    [Arguments("no", "n", "")]
    [Arguments("capital-no", "N", "")]
    [Arguments("enter", "\r", "")]
    [Arguments("left", "←\r", "N")]
    [Arguments("right", "→\r", "N")]
    [Arguments("up", "↑\r", "N")]
    [Arguments("down", "↓\r", "N")]
    [Arguments("h", "h\r", "N")]
    [Arguments("j", "j\r", "N")]
    [Arguments("k", "k\r", "N")]
    [Arguments("l", "l\r", "N")]
    [Arguments("capital-h", "H\r", "N")]
    [Arguments("capital-j", "J\r", "N")]
    [Arguments("capital-k", "K\r", "N")]
    [Arguments("capital-l", "L\r", "N")]
    [Arguments("twice", "→←\r", "NY")]
    [Arguments("ignored-x", "x\r", "")]
    [Arguments("ignored-tab", "\t\r", "")]
    [Arguments("escape", "\u001b", "")]
    [Arguments("escape", "\u0001", "")]
    [Arguments("control-c", "\u0003", "")]
    public async Task DecisionMatchesReference(string id, string keys, string cursors, CancellationToken ct)
    {
        using JsonDocument oracle = await RequestGuardOracle.OpenAsync("manual-approval", ct);
        JsonElement expected = oracle.RootElement.GetProperty("decisions").EnumerateArray()
            .Single(candidate => candidate.GetProperty("id").GetString() == id);
        var console = new ScriptedConsole(ct);
        foreach (char key in keys)
        {
            console.Send(Input(key));
        }

        var gate = new ManualApprovalGate(console);
        var actual = await RequestGuardOracle.OutcomeAsync(() => gate.AcquireAsync(ct));

        await RequestGuardOracle.AssertOutcomeAsync(actual, expected);
        string[] rendered = [Initial, .. cursors.Select(static cursor => cursor == 'Y' ? Yes : No)];
        await Assert.That(console.Prompts.SequenceEqual(rendered)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task WinPtyControlCRejectsWithoutModifierFlags(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var gate = new ManualApprovalGate(console);
        console.Send(ApprovalInput.Key((ConsoleKey)3, '\u0003'));
        console.Send(Input('\r'));

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(console.Prompts.SequenceEqual([Initial])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SpaceDoesNotSubmitOrMoveSelection(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var gate = new ManualApprovalGate(console);
        console.Send(ApprovalInput.Key(ConsoleKey.Spacebar, ' '));
        Task approval = gate.AcquireAsync(ct).AsTask();
        await Assert.That(approval.IsCompleted).IsFalse();
        console.Send(Input('\r'));
        await approval.WaitAsync(ct);
        await Assert.That(console.Prompts.SequenceEqual([Initial])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EarlyEofRejectsEveryRequestAndWarnsOnce(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var logger = new RequestGuardTestLogger<ManualApprovalGate>();
        var gate = new ManualApprovalGate(console, logger);
        console.Send(ApprovalInput.EndOfInput);
        console.Send(ApprovalInput.EndOfInput);

        for (int i = 0; i < 2; i++)
        {
            var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());
            await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        }

        await Assert.That(console.Prompts.SequenceEqual([Initial, Initial])).IsTrue();
        RequestGuardTestLogger<ManualApprovalGate>.Warning warning = logger.Warnings.Single();
        await Assert.That(warning.EventName).IsEqualTo("WarnEndOfInput");
        await Assert.That(warning.Message).IsEqualTo("Manual approval requires interactive input. Request rejected.");
    }

    [Test, Timeout(10_000)]
    public async Task PendingPromptsFollowRequestOrderAndRemoveAnAbortedWaiter(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var gate = new ManualApprovalGate(console);
        using var aborted = new CancellationTokenSource();

        Task first = gate.AcquireAsync(ct).AsTask();
        Task cancelled = gate.AcquireAsync(aborted.Token).AsTask();
        Task second = gate.AcquireAsync(ct).AsTask();
        Task third = gate.AcquireAsync(ct).AsTask();
        aborted.Cancel();
        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(ct));
        await Assert.That(cancellation!.CancellationToken).IsEqualTo(aborted.Token);
        await Assert.That(console.Prompts.SequenceEqual([Initial])).IsTrue();

        console.Send(Input('y'));
        await first.WaitAsync(ct);
        console.Send(Input('n'));
        var refused = await Assert.ThrowsAsync<ProxyErrorException>(() => second.WaitAsync(ct));
        await Assert.That(refused!.Error.HttpStatus).IsEqualTo(403);
        console.Send(Input('y'));
        await third.WaitAsync(ct);
        await Assert.That(console.Prompts.SequenceEqual([Initial, Initial, Initial])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ActiveAbortDoesNotGiveItsAnswerToTheNextRequest(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var gate = new ManualApprovalGate(console);
        using var aborted = new CancellationTokenSource();
        Task first = gate.AcquireAsync(aborted.Token).AsTask();
        Task next = gate.AcquireAsync(ct).AsTask();
        aborted.Cancel();

        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => first.WaitAsync(ct));
        await Assert.That(cancellation!.CancellationToken).IsEqualTo(aborted.Token);
        await Assert.That(console.Prompts.SequenceEqual([Initial])).IsTrue();
        console.Send(Input('y'));
        console.Send(Input('n'));

        var refused = await Assert.ThrowsAsync<ProxyErrorException>(() => next.WaitAsync(ct));
        await Assert.That(refused!.Error.HttpStatus).IsEqualTo(403);
        await Assert.That(console.Prompts.SequenceEqual([Initial, Initial])).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConsoleRestoresControlCModeAfterReadingCancel(bool previousMode, CancellationToken ct)
    {
        bool mode = previousMode;
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            () => false,
            () => mode,
            value => mode = value,
            () => mode ? Input('\u0003').KeyInfo : Input('y').KeyInfo,
            output);

        var gate = new ManualApprovalGate(console);
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(mode).IsEqualTo(previousMode);
        await Assert.That(output.ToString()).IsEqualTo(Initial + output.NewLine);
    }

    [Test, Timeout(10_000)]
    public async Task RedirectedStdinRejectsWithoutEnteringRawMode(CancellationToken ct)
    {
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            () => true,
            () => throw new InvalidOperationException("redirected input has no raw mode"),
            _ => throw new InvalidOperationException("redirected input has no raw mode"),
            () => throw new InvalidOperationException("redirected input must not be read"),
            output);

        var gate = new ManualApprovalGate(console);
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(output.ToString()).IsEqualTo(string.Empty);
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitedRequestDoesNotPrompt(CancellationToken ct)
    {
        var console = new ScriptedConsole(ct);
        var limiter = new RequestRateLimiter(10, wait: false, new FakeTimeProvider());
        var chain = new RequestGuardChain(limiter, new ManualApprovalGate(console));
        console.Send(Input('n'));
        var first = await Assert.ThrowsAsync<ProxyErrorException>(
            () => chain.AcquireAsync(ErrorDialectKind.OpenAi, ct).AsTask());
        var second = await Assert.ThrowsAsync<ProxyErrorException>(
            () => chain.AcquireAsync(ErrorDialectKind.Anthropic, ct).AsTask());

        await Assert.That(first!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(second!.Error.Kind).IsEqualTo(ProxyErrorKind.RateLimited);
        await Assert.That(console.Prompts.SequenceEqual([Initial])).IsTrue();
    }

    private static ApprovalInput Input(char key) => key switch
    {
        '\u0001' => ApprovalInput.Cancel,
        '\u0003' => ApprovalInput.Key(ConsoleKey.C, key, ConsoleModifiers.Control),
        '\u001b' => ApprovalInput.Key(ConsoleKey.Escape, key),
        '\r' => ApprovalInput.Key(ConsoleKey.Enter, key),
        '\t' => ApprovalInput.Key(ConsoleKey.Tab, key),
        '←' => ApprovalInput.Key(ConsoleKey.LeftArrow, '\0'),
        '→' => ApprovalInput.Key(ConsoleKey.RightArrow, '\0'),
        '↑' => ApprovalInput.Key(ConsoleKey.UpArrow, '\0'),
        '↓' => ApprovalInput.Key(ConsoleKey.DownArrow, '\0'),
        _ => ApprovalInput.Key((ConsoleKey)char.ToUpperInvariant(key), key),
    };

    private sealed class ScriptedConsole(CancellationToken testToken) : IApprovalConsole, IApprovalPrompt
    {
        private readonly Channel<ApprovalInput> _inputs = Channel.CreateUnbounded<ApprovalInput>();
        private int _open;

        internal ConcurrentQueue<string> Prompts { get; } = new();

        public IApprovalPrompt OpenPrompt()
        {
            if (Interlocked.Exchange(ref _open, 1) != 0)
            {
                throw new InvalidOperationException("Approval prompts overlapped.");
            }

            return this;
        }

        public void Prompt(string text) => Prompts.Enqueue(text);

        public ValueTask<ApprovalInput> ReadAsync() => _inputs.Reader.ReadAsync(testToken);

        public void Dispose() => Volatile.Write(ref _open, 0);

        internal void Send(ApprovalInput input) => _inputs.Writer.TryWrite(input);
    }
}
