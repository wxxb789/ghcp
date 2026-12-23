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
    [Arguments("enter", "↵", "")]
    [Arguments("left", "←↵", "N")]
    [Arguments("right", "→↵", "N")]
    [Arguments("up", "↑↵", "N")]
    [Arguments("down", "↓↵", "N")]
    [Arguments("h", "h↵", "N")]
    [Arguments("j", "j↵", "N")]
    [Arguments("k", "k↵", "N")]
    [Arguments("l", "l↵", "N")]
    [Arguments("capital-h", "H↵", "N")]
    [Arguments("capital-j", "J↵", "N")]
    [Arguments("capital-k", "K↵", "N")]
    [Arguments("capital-l", "L↵", "N")]
    [Arguments("twice", "→←↵", "NY")]
    [Arguments("ignored-x", "x↵", "")]
    [Arguments("ignored-tab", "⇥↵", "")]
    [Arguments("escape", "⎋", "")]
    [Arguments("escape", "⊗", "")]
    [Arguments("control-c", "⌃", "")]
    public async Task DecisionMatchesReference(string id, string keys, string cursors, CancellationToken ct)
    {
        using JsonDocument oracle = await RequestGuardOracle.OpenAsync("manual-approval", ct);
        JsonElement expected = oracle.RootElement.GetProperty("decisions").EnumerateArray()
            .Single(candidate => candidate.GetProperty("id").GetString() == id);
        var console = new ScriptedConsole();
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
        var console = new ScriptedConsole();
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
        var console = new ScriptedConsole();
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
        var console = new ScriptedConsole();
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
        var console = new ScriptedConsole();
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
    [Arguments(false)]
    [Arguments(true)]
    public async Task ActiveAbortHandsOffWithoutAnAnswerAndDiscardsBufferedKeys(bool staleAnswer, CancellationToken ct)
    {
        var clock = new ApprovalPollClock();
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        var modes = new List<bool>();
        bool mode = false;
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            clock,
            () => false,
            () => mode,
            value =>
            {
                mode = value;
                modes.Add(value);
            },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            output,
            stdinIsBackground: () => false);
        var gate = new ManualApprovalGate(console);
        using var aborted = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task first = gate.AcquireAsync(aborted.Token).AsTask();
        await clock.Polls.ReadAsync(ct);
        Task next = gate.AcquireAsync(ct).AsTask();
        await Assert.That(output.ToString()).IsEqualTo(Initial);
        if (staleAnswer)
        {
            keys.Enqueue(Input('y').KeyInfo);
        }

        aborted.Cancel();

        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => first.WaitAsync(ct));
        await Assert.That(cancellation!.CancellationToken).IsEqualTo(aborted.Token);
        Task<TimeSpan> nextPoll = clock.Polls.ReadAsync(ct).AsTask();
        await Assert.That(ReferenceEquals(await Task.WhenAny(next, nextPoll), nextPoll)).IsTrue();
        await Assert.That(output.ToString()).IsEqualTo(Initial + output.NewLine + Initial);

        keys.Enqueue(Input('n').KeyInfo);
        clock.Advance(await nextPoll);
        var refused = await Assert.ThrowsAsync<ProxyErrorException>(() => next.WaitAsync(ct));
        await Assert.That(refused!.Error.HttpStatus).IsEqualTo(403);
        await Assert.That(modes.SequenceEqual([true, false, true, false])).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConsoleRestoresControlCModeAfterReadingCancel(bool previousMode, CancellationToken ct)
    {
        var clock = new ApprovalPollClock();
        bool mode = previousMode;
        bool keyAvailable = false;
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            clock,
            () => false,
            () => mode,
            value => mode = value,
            () => keyAvailable,
            () =>
            {
                keyAvailable = false;
                return mode ? Input('\u0003').KeyInfo : Input('y').KeyInfo;
            },
            output,
            stdinIsBackground: () => false);

        var gate = new ManualApprovalGate(console);
        Task approval = gate.AcquireAsync(ct).AsTask();
        await clock.Polls.ReadAsync(ct);
        keyAvailable = true;
        clock.Advance(TimeSpan.FromMilliseconds(25));
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => approval.WaitAsync(ct));

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(mode).IsEqualTo(previousMode);
        await Assert.That(output.ToString()).IsEqualTo(Initial + output.NewLine);
    }

    [Test, Timeout(10_000)]
    [Arguments("nul")]
    [Arguments("eot")]
    public async Task KeylessConsoleEofIsNotAnIgnoredKey(string label, CancellationToken ct)
    {
        char character = label switch
        {
            "nul" => '\0',
            "eot" => '\u0004',
            _ => throw new ArgumentOutOfRangeException(nameof(label), label, null),
        };
        bool keyAvailable = false;
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            _ => { },
            () => keyAvailable,
            () =>
            {
                keyAvailable = false;
                return new ConsoleKeyInfo(character, 0, false, false, false);
            },
            TextWriter.Null,
            stdinIsBackground: () => false);

        using IApprovalPrompt prompt = console.OpenPrompt();
        keyAvailable = true;
        ApprovalInput input = await prompt.ReadAsync(ct);

        await Assert.That(input.Kind).IsEqualTo(ApprovalInputKind.EndOfInput);
    }

    [Test, Timeout(10_000)]
    [Arguments('=')]
    [Arguments('!')]
    public async Task KeylessPrintableIsIgnoredInsteadOfEndingInput(char character, CancellationToken ct)
    {
        var clock = new ApprovalPollClock();
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        var console = new BclApprovalConsole(
            clock,
            () => false,
            () => false,
            _ => { },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            TextWriter.Null,
            stdinIsBackground: () => false,
            isEndOfInputCharacter: static candidate => candidate is '\0' or '\u0004');
        var gate = new ManualApprovalGate(console);

        // Unix ReadKey reports an ordinary printable key without a ConsoleKey value. Treating that as
        // end of input would refuse a request the operator never answered.
        keys.Enqueue(new ConsoleKeyInfo(character, 0, shift: false, alt: false, control: false));
        Task approval = gate.AcquireAsync(ct).AsTask();
        TimeSpan next = await clock.Polls.ReadAsync(ct);
        await Assert.That(approval.IsCompleted).IsFalse();
        keys.Enqueue(Input('y').KeyInfo);
        clock.Advance(next);
        await approval.WaitAsync(ct);
    }

    [Test, Timeout(10_000)]
    public async Task KeylessLetterNeverApprovesTheRequest(CancellationToken ct)
    {
        var clock = new ApprovalPollClock();
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        var console = new BclApprovalConsole(
            clock,
            () => false,
            () => false,
            _ => { },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            TextWriter.Null,
            stdinIsBackground: () => false,
            isEndOfInputCharacter: static candidate => candidate is '\0' or '\u0004');
        var gate = new ManualApprovalGate(console);

        // A keyless 'y' is the character a terminal can be told ends input, so it is never a decision:
        // only a real ConsoleKey.Y approves, and the following 'n' is what the gate acts on.
        keys.Enqueue(new ConsoleKeyInfo('y', 0, shift: false, alt: false, control: false));
        Task approval = gate.AcquireAsync(ct).AsTask();
        TimeSpan next = await clock.Polls.ReadAsync(ct);
        await Assert.That(approval.IsCompleted).IsFalse();
        keys.Enqueue(Input('n').KeyInfo);
        clock.Advance(next);
        var refused = await Assert.ThrowsAsync<ProxyErrorException>(() => approval.WaitAsync(ct));

        await Assert.That(refused!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
    }

    [Test, Timeout(10_000)]
    [Arguments('z')]
    [Arguments('|')]
    [Arguments('y')]
    public async Task ConfiguredTerminalEndOfInputCharacterEndsThePrompt(char configured, CancellationToken ct)
    {
        bool keyAvailable = false;
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            _ => { },
            () => keyAvailable,
            () =>
            {
                keyAvailable = false;
                return new ConsoleKeyInfo(configured, 0, shift: false, alt: false, control: false);
            },
            TextWriter.Null,
            stdinIsBackground: () => false,
            // A terminal can be told that any character ends input; the console asks it instead of
            // assuming the default EOT.
            isEndOfInputCharacter: candidate => candidate == configured);

        using IApprovalPrompt prompt = console.OpenPrompt();
        keyAvailable = true;
        ApprovalInput input = await prompt.ReadAsync(ct);

        await Assert.That(input.Kind).IsEqualTo(ApprovalInputKind.EndOfInput);
    }

    [Test, Timeout(10_000)]
    public async Task HungUpStdinWhileDrainingRejectsWithoutPollingItForever(CancellationToken ct)
    {
        var modes = new List<bool>();
        bool mode = false;
        int reads = 0;
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => mode,
            value =>
            {
                mode = value;
                modes.Add(value);
            },
            // A hung-up TTY keeps reporting a key available and returns EOF on every read.
            () => true,
            () =>
            {
                reads++;
                return new ConsoleKeyInfo('\0', 0, false, false, false);
            },
            TextWriter.Null,
            stdinIsBackground: () => false);
        var logger = new RequestGuardTestLogger<ManualApprovalGate>();
        var gate = new ManualApprovalGate(console, logger);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(403);
        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(modes.SequenceEqual([true, false])).IsTrue();
        RequestGuardTestLogger<ManualApprovalGate>.Warning warning = logger.Warnings.Single();
        await Assert.That(warning.EventName).IsEqualTo("WarnEndOfInput");
        await Assert.That(warning.Message).IsEqualTo("Manual approval requires interactive input. Request rejected.");
    }

    [Test, Timeout(10_000)]
    public async Task DetachedConsoleRejectsApprovalEvenIfControlCModeCannotBeRestored(CancellationToken ct)
    {
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            mode =>
            {
                if (!mode)
                {
                    throw new IOException("Terminal detached before restoring its mode.");
                }
            },
            () => throw new IOException("Terminal detached before reading a key."),
            () => throw new InvalidOperationException("No key available."),
            TextWriter.Null,
            stdinIsBackground: () => false);

        var gate = new ManualApprovalGate(console);
        var refused = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());
        await Assert.That(refused!.Error.HttpStatus).IsEqualTo(403);
    }

    [Test, Timeout(10_000)]
    public async Task KeyProbeFailureWhileDrainingRejectsWithoutRenderingAPrompt(CancellationToken ct)
    {
        var modes = new List<bool>();
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            modes.Add,
            () => throw new IOException("Terminal detached before reporting a key."),
            () => throw new InvalidOperationException("No key available."),
            output,
            stdinIsBackground: () => false);
        var gate = new ManualApprovalGate(console);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        // A console that cannot prove its buffer clean is refused: no prompt the user cannot answer.
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(output.ToString()).IsEqualTo(string.Empty);
        await Assert.That(modes.SequenceEqual([true, false])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task UnrenderedPromptRejectsEvenWithAQueuedYes(CancellationToken ct)
    {
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        // The operator cannot see the prompt: a queued 'y' must never approve it.
        var output = new DetachedWriter(() => keys.Enqueue(Input('y').KeyInfo));
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            _ => { },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            output,
            stdinIsBackground: () => false);
        var gate = new ManualApprovalGate(console);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        // The initial render failed, so the gate never read the queued key.
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(output.Attempts).IsGreaterThan(0);
    }

    [Test, Timeout(10_000)]
    public async Task FailedRedrawRejectsTheYesQueuedBehindIt(CancellationToken ct)
    {
        var console = new ScriptedConsole { SuccessfulRenders = 1 };
        var gate = new ManualApprovalGate(console);
        // Two cursor moves leave Yes selected; the redraws that would show each move fail, so the
        // queued Enter must never approve a selection the operator never saw.
        console.Send(Input('→'));
        console.Send(Input('→'));
        console.Send(Input('↵'));

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(console.Prompts.SequenceEqual([Initial, No])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task TeardownFailureAfterADecisionKeepsTheApproval(CancellationToken ct)
    {
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        // The key arrives after the operator has seen the prompt, exactly as a live terminal types.
        var output = new TeardownFailingWriter(() => keys.Enqueue(Input('y').KeyInfo));
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            _ => { },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            output,
            stdinIsBackground: () => false);
        var gate = new ManualApprovalGate(console);

        // The prompt rendered and the operator answered yes; only the closing newline failed.
        await gate.AcquireAsync(ct);

        await Assert.That(output.ToString()).Contains(Initial);
    }

    [Test, Timeout(10_000)]
    public async Task UnboundedKeyFloodWhileDrainingRejectsWithoutOpeningAPrompt(CancellationToken ct)
    {
        var modes = new List<bool>();
        bool mode = false;
        int reads = 0;
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => mode,
            value =>
            {
                mode = value;
                modes.Add(value);
            },
            // A flooding TTY keeps reporting a key available and always returns another key.
            () => true,
            () =>
            {
                reads++;
                return Input('y').KeyInfo;
            },
            TextWriter.Null,
            stdinIsBackground: () => false);
        var gate = new ManualApprovalGate(console);

        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        // The drain stopped at its bound and refused: stale keys must never answer a new prompt.
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(403);
        await Assert.That(reads).IsEqualTo(64);
        await Assert.That(modes.SequenceEqual([true, false])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SustainedTypingWhileClosingDrainsABoundedNumberAndReturns(CancellationToken ct)
    {
        var modes = new List<bool>();
        bool mode = false;
        bool keyAvailable = false;
        int reads = 0;
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => mode,
            value =>
            {
                mode = value;
                modes.Add(value);
            },
            () => keyAvailable,
            () =>
            {
                reads++;
                return Input('n').KeyInfo;
            },
            TextWriter.Null,
            stdinIsBackground: () => false);

        using IApprovalPrompt prompt = console.OpenPrompt();
        keyAvailable = true;
        prompt.Dispose();

        // A close that drained without a bound would spin on the flood instead of releasing the queue.
        await Assert.That(reads).IsEqualTo(64);
        await Assert.That(modes.SequenceEqual([true, false])).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RedirectedStdinRejectsWithoutEnteringRawMode(CancellationToken ct)
    {
        using var output = new StringWriter();
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => true,
            () => throw new InvalidOperationException("redirected input has no raw mode"),
            _ => throw new InvalidOperationException("redirected input has no raw mode"),
            () => throw new InvalidOperationException("redirected input must not be polled"),
            () => throw new InvalidOperationException("redirected input must not be read"),
            output,
            stdinIsBackground: () => false);

        var gate = new ManualApprovalGate(console);
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(output.ToString()).IsEqualTo(string.Empty);
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitedRequestDoesNotPrompt(CancellationToken ct)
    {
        var console = new ScriptedConsole();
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

    [Test, Timeout(10_000)]
    public async Task BufferedKeysNeverApproveTheNextPrompt(CancellationToken ct)
    {
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => false,
            _ => { },
            () => !keys.IsEmpty,
            () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
            TextWriter.Null,
            stdinIsBackground: () => false);

        keys.Enqueue(Input('y').KeyInfo);
        using (IApprovalPrompt first = console.OpenPrompt())
        {
            keys.Enqueue(Input('n').KeyInfo);
            await Assert.That((await first.ReadAsync(ct)).KeyInfo.KeyChar).IsEqualTo('n');
        }

        // A key pressed after the first prompt closed must not answer the second prompt.
        keys.Enqueue(Input('y').KeyInfo);
        using IApprovalPrompt second = console.OpenPrompt();
        keys.Enqueue(Input('n').KeyInfo);
        await Assert.That((await second.ReadAsync(ct)).KeyInfo.KeyChar).IsEqualTo('n');
    }

    [Test, Timeout(10_000)]
    public async Task BackgroundProcessGroupStdinRejectsWithoutEnteringRawMode(CancellationToken ct)
    {
        var console = new BclApprovalConsole(
            new FakeTimeProvider(),
            () => false,
            () => throw new InvalidOperationException("background input has no raw mode"),
            _ => throw new InvalidOperationException("background input has no raw mode"),
            () => throw new InvalidOperationException("background input must not be polled"),
            () => throw new InvalidOperationException("background input must not be read"),
            TextWriter.Null,
            stdinIsBackground: () => true);

        var gate = new ManualApprovalGate(console);
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(403);
    }

    [Test, Timeout(10_000)]
    public async Task FullPendingQueueRejectsInsteadOfGrowing(CancellationToken ct)
    {
        var console = new ScriptedConsole();
        var gate = new ManualApprovalGate(console, maxPending: 1);

        Task first = gate.AcquireAsync(ct).AsTask();
        Task queued = gate.AcquireAsync(ct).AsTask();
        var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());
        await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.QueueFull);
        await Assert.That(failure.Error.HttpStatus).IsEqualTo(503);
        await Assert.That(failure.Error.Message).IsEqualTo("Approval queue full");

        console.Send(Input('y'));
        await first.WaitAsync(ct);
        console.Send(Input('y'));
        await queued.WaitAsync(ct);
        await Assert.That(console.Prompts.SequenceEqual([Initial, Initial])).IsTrue();
    }

    private static ApprovalInput Input(char key) => key switch
    {
        '⊗' or '\u0001' => ApprovalInput.Cancel,
        '⌃' or '\u0003' => ApprovalInput.Key(ConsoleKey.C, '\u0003', ConsoleModifiers.Control),
        '⎋' or '\u001b' => ApprovalInput.Key(ConsoleKey.Escape, '\u001b'),
        '↵' or '\r' => ApprovalInput.Key(ConsoleKey.Enter, '\r'),
        '⇥' or '\t' => ApprovalInput.Key(ConsoleKey.Tab, '\t'),
        '←' => ApprovalInput.Key(ConsoleKey.LeftArrow, '\0'),
        '→' => ApprovalInput.Key(ConsoleKey.RightArrow, '\0'),
        '↑' => ApprovalInput.Key(ConsoleKey.UpArrow, '\0'),
        '↓' => ApprovalInput.Key(ConsoleKey.DownArrow, '\0'),
        _ => ApprovalInput.Key((ConsoleKey)char.ToUpperInvariant(key), key),
    };

    /// <summary>An output writer whose terminal detached: every write fails.</summary>
    private sealed class DetachedWriter(Action? onWrite = null) : StringWriter
    {
        public int Attempts { get; private set; }

        private void BeforeWrite()
        {
            Attempts++;
            onWrite?.Invoke();
        }

        public override void Write(char value)
        {
            BeforeWrite();
            throw new IOException("Terminal detached while writing.");
        }

        public override void Write(string? value)
        {
            BeforeWrite();
            throw new IOException("Terminal detached while writing.");
        }

        public override void WriteLine()
        {
            BeforeWrite();
            throw new IOException("Terminal detached while writing.");
        }

        public override void Flush()
        {
            BeforeWrite();
            throw new IOException("Terminal detached while flushing.");
        }
    }

    /// <summary>An output writer whose initial writes succeed and whose teardown newline fails.</summary>
    private sealed class TeardownFailingWriter(Action? onWrite = null) : StringWriter
    {
        public override void Write(string? value)
        {
            onWrite?.Invoke();
            base.Write(value);
        }

        public override void WriteLine() => throw new IOException("Terminal detached while closing.");
    }

    private sealed class ApprovalPollClock : FakeTimeProvider
    {
        private readonly Channel<TimeSpan> _polls = Channel.CreateUnbounded<TimeSpan>();

        internal ChannelReader<TimeSpan> Polls => _polls.Reader;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            _polls.Writer.TryWrite(dueTime);
            return timer;
        }
    }

    private sealed class ScriptedConsole : IApprovalConsole, IApprovalPrompt
    {
        private readonly Channel<ApprovalInput> _inputs = Channel.CreateUnbounded<ApprovalInput>();
        private int _open;

        internal ConcurrentQueue<string> Prompts { get; } = new();

        /// <summary>Renders that reach the terminal before one reports a detached terminal.</summary>
        internal int SuccessfulRenders { get; init; } = int.MaxValue;

        public IApprovalPrompt OpenPrompt()
        {
            if (Interlocked.Exchange(ref _open, 1) != 0)
            {
                throw new InvalidOperationException("Approval prompts overlapped.");
            }

            return this;
        }

        public bool Prompt(string text)
        {
            Prompts.Enqueue(text);
            return Prompts.Count <= SuccessfulRenders;
        }

        public ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken) => _inputs.Reader.ReadAsync(cancellationToken);

        public void Dispose() => Volatile.Write(ref _open, 0);

        internal void Send(ApprovalInput input) => _inputs.Writer.TryWrite(input);
    }
}
