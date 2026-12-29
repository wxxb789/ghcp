using System.Collections.Concurrent;
using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal sealed class M365BrokerChain(
    IEnumerable<IM365TokenBroker> backends,
    TimeProvider time,
    M365BrokerTimeouts timeouts,
    CancellationToken stopping,
    Action<string>? installNotice = null) : IDisposable
{
    private readonly Dictionary<string, IM365TokenBroker> registered = backends.ToDictionary(
        backend => backend.Name, StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> unhealthy = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> installing = new(StringComparer.Ordinal);
    private readonly object installSync = new();
    private readonly CancellationTokenSource background = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    private readonly HashSet<Task> installTasks = [];
    private bool disposed;

    internal bool HasBackends => registered.Count > 0;

    internal bool PlatformSupported =>
        registered.Count > 0 && registered.Values.All(static backend => backend.PlatformSupported);

    internal async Task<IReadOnlyList<M365BackendStatus>> StatusAsync(M365BrokerOptions options, CancellationToken ct)
    {
        var states = new List<M365BackendStatus>(options.AuthBackends.Count);
        foreach (string name in options.AuthBackends)
        {
            IM365TokenBroker backend = registered[name];
            M365BrokerResult<M365BackendAvailability> result = await AvailabilityAsync(backend, null, ct, inspect: true);
            M365BackendAvailability? availability = result.Value;
            M365BackendInstallState install = await backend.VerifyInstalledAsync(ct);
            states.Add(new(name, availability?.Kind ?? M365AvailabilityKind.Unavailable,
                (availability?.Cause ?? result.Failure?.Cause) is { } cause ? M365FailureText.Bound(cause) : null,
                install.Cause is { } installCause ? install with { Cause = M365FailureText.Bound(installCause) } : install,
                backend.PinnedVersion));
        }

        return states;
    }

    internal async Task<IReadOnlyList<M365BackendInstallState>> VerifyInstalledAsync(
        M365BrokerOptions options, CancellationToken ct)
    {
        var states = new List<M365BackendInstallState>(options.AuthBackends.Count);
        foreach (string name in options.AuthBackends)
        {
            ct.ThrowIfCancellationRequested();
            states.Add(await registered[name].VerifyInstalledAsync(ct));
        }

        return states;
    }

    internal Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> AccountsAsync(
        M365BrokerOptions options, CancellationToken ct) =>
        RunAsync(options, PassKind.Accounts, ReadAccountsAsync, ct);

    internal async Task<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken ct)
    {
        if (!registered.TryGetValue("msal", out IM365TokenBroker? backend))
        {
            return M365BrokerResults.Fail<M365BackendInstallState>(
                M365FailureClass.Unavailable, "msal backend is not registered");
        }

        if (backend.GetInstallState().Kind == M365InstallKind.NotApplicable)
        {
            M365BrokerResult<M365BackendAvailability> availability = await AvailabilityAsync(backend, null, ct);
            string cause = availability.Failure?.Cause
                ?? availability.Value?.Cause
                ?? "msal installation is not supported on this platform";
            return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cause);
        }

        return await backend.InstallAsync(notice, ct);
    }

    internal M365BackendInstallState GetInstallState() =>
        registered.TryGetValue("msal", out IM365TokenBroker? backend)
            ? backend.GetInstallState()
            : M365BackendInstallState.NotApplicable;

    internal Task<M365BrokerResult<M365BrokerToken>> TokenAsync(
        M365BrokerOptions options, Func<string?> readPin, Action<string> pin, CancellationToken ct) =>
        RunAsync(options, PassKind.Silent, async (backend, cap, token) =>
        {
            M365BrokerAccount? selected = null;
            string? homeAccountId = readPin();
            if (homeAccountId is null)
            {
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> accounts =
                    await ReadAccountsAsync(backend, cap, token);
                if (accounts.Failure is { } failure)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(failure);
                }

                selected = M365AccountSelection.Select(accounts.Value!, options);
                homeAccountId = selected?.HomeAccountId;
                if (homeAccountId is null)
                {
                    return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.NoUniqueAccount,
                        "no unique account on the first ready backend");
                }

                pin(homeAccountId);
            }

            M365BrokerResult<M365BrokerToken> result = await M365BrokerDeadline.RunAsync(
                callback => backend.AcquireSilentAsync(homeAccountId, callback), timeouts.Call, time, token, cap);
            return WithBackend(result, backend.Name, homeAccountId, selected);
        }, ct);

    internal Task<M365BrokerResult<M365BrokerToken>> SignInAsync(
        M365BrokerOptions options, Func<string?> readPin, CancellationToken ct) =>
        RunAsync(options, PassKind.Interactive, async (backend, cap, token) =>
        {
            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> accounts = await ReadAccountsAsync(backend, cap, token);
            if (accounts.Failure is { } failure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(failure);
            }

            string? homeAccountId = readPin();
            M365BrokerAccount? selected = homeAccountId is null
                ? M365AccountSelection.Select(accounts.Value!, options)
                : accounts.Value!.FirstOrDefault(account => account.HomeAccountId == homeAccountId);
            string? hint = selected is null && options.Selector is { } selector && selector.Contains('@')
                ? selector
                : null;
            M365BrokerResult<M365BrokerToken> result = await M365BrokerDeadline.RunAsync(
                callback => backend.SignInAsync(selected, hint, callback), timeouts.SignIn, time, token, cap);
            return WithBackend(result, backend.Name, selected?.HomeAccountId ?? homeAccountId, selected);
        }, ct);

    private async Task<M365BrokerResult<T>> RunAsync<T>(
        M365BrokerOptions options, PassKind mode,
        Func<IM365TokenBroker, M365PassCap?, CancellationToken, ValueTask<M365BrokerResult<T>>> operation,
        CancellationToken cancellationToken) where T : class
    {
        using var callerOrStopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping);
        // One gate for every pass: the silent pass arms its deadline, and every pass stops when the caller
        // or the host shuts down, so a background install launch can never outrun either signal.
        using M365PassCap cap = new(
            time,
            mode == PassKind.Silent ? timeouts.Pass : null,
            cancellationToken,
            stopping,
            callerOrStopping.Token);
        var entries = new List<M365BackendFailure>();
        for (int index = 0; index < options.AuthBackends.Count; index++)
        {
            string name = options.AuthBackends[index];
            bool hasNext = index + 1 < options.AuthBackends.Count;
            // Both the caller's own token and the pass token (caller, pass cap and stopping) must be
            // clear before another backend is tried: neither a caller cancellation nor a stopping host
            // may spend a fallback.
            if (cancellationToken.IsCancellationRequested || stopping.IsCancellationRequested
                || callerOrStopping.IsCancellationRequested || cap.TimedOut)
            {
                return Fail<T>(
                    entries, StoppedClass(cap, cancellationToken, stopping) ?? M365FailureClass.Cancelled,
                    cancellationToken.IsCancellationRequested);
            }

            if (mode == PassKind.Silent && unhealthy.TryGetValue(name, out long since))
            {
                if (time.GetElapsedTime(since) < timeouts.Unhealthy)
                {
                    entries.Add(new(name, M365FailureClass.Backend, null, "backend is temporarily unhealthy"));
                    continue;
                }

                unhealthy.TryRemove(new KeyValuePair<string, long>(name, since));
            }

            IM365TokenBroker backend = registered[name];
            M365BrokerResult<M365BackendAvailability> availability = await AvailabilityAsync(backend, cap, callerOrStopping.Token);
            M365BrokerFailure failure;
            bool called = availability.Value?.Kind == M365AvailabilityKind.Ready;
            if (called)
            {
                M365BrokerResult<T> result = await operation(backend, cap, callerOrStopping.Token);
                if (result.Value is not null)
                {
                    return result;
                }

                failure = result.Failure!;
            }
            else if (availability.Failure is { } unavailable)
            {
                failure = unavailable;
            }
            else
            {
                M365BackendAvailability state = availability.Value!;
                if (state.Kind == M365AvailabilityKind.Installable && mode != PassKind.Accounts)
                {
                    // The pass gate holds the launch: a caller cancellation, a host shutdown or an
                    // expiring cap that won the lock first is never overtaken by a background install.
                    cap.TryRunWhileActive(() => StartInstall(backend));
                }

                failure = new(state.Kind == M365AvailabilityKind.Installable
                    ? M365FailureClass.Installable : M365FailureClass.Unavailable, state.Code,
                    state.Cause ?? "backend is not available");
            }

            entries.Add(new(name, failure.Class, failure.Code, M365FailureText.Bound(failure.Cause)));
            if (failure.Class is M365FailureClass.Backend or M365FailureClass.Timeout && mode != PassKind.Accounts)
            {
                unhealthy[name] = time.GetTimestamp();
            }

            bool terminal = failure.Class is not (M365FailureClass.Unavailable or M365FailureClass.Installable);
            bool stopsPass = (called && mode is PassKind.Interactive or PassKind.Accounts) ||
                (mode == PassKind.Interactive && terminal) ||
                failure.Class is M365FailureClass.InteractionRequired or M365FailureClass.NoUniqueAccount or M365FailureClass.Cancelled;
            bool passStopped = cancellationToken.IsCancellationRequested || stopping.IsCancellationRequested
                || callerOrStopping.IsCancellationRequested || cap.TimedOut;
            if (stopsPass || (hasNext && passStopped))
            {
                // A retriable result ends the pass early only when another backend was still left and
                // caller cancellation, host shutdown, or the pass cap blocked that fallback. When the
                // last backend has already returned its own failure, no fallback was blocked.
                M365FailureClass kind = !stopsPass && hasNext && passStopped
                    ? StoppedClass(cap, cancellationToken, stopping) ?? failure.Class
                    : failure.Class;
                return Fail<T>(entries, kind, cancellationToken.IsCancellationRequested);
            }
        }

        // Every backend has now returned its own result: no fallback was blocked, so report the real
        // exhausted-pass failure instead of overwriting the final backend's result with a late cap.
        return Fail<T>(
            entries,
            mode == PassKind.Accounts ? M365FailureClass.Unavailable : null,
            cancellationToken.IsCancellationRequested);
    }

    /// <summary>
    /// The class of a pass that stopped before its last backend: caller cancellation or host shutdown
    /// reports <see cref="M365FailureClass.Cancelled"/>, and a pass cap that stopped the fallback
    /// reports <see cref="M365FailureClass.Timeout"/> wherever the chain noticed it.
    /// </summary>
    private static M365FailureClass? StoppedClass(
        M365PassCap? cap, CancellationToken cancellationToken, CancellationToken stopping) =>
        cancellationToken.IsCancellationRequested || stopping.IsCancellationRequested ? M365FailureClass.Cancelled
        : cap?.TimedOut == true ? M365FailureClass.Timeout
        : null;

    private static M365BrokerResult<T> Fail<T>(
        List<M365BackendFailure> entries, M365FailureClass? kind = null, bool callerCancelled = false)
        where T : class
    {
        // An exhausted backend that only needs an install is never a top-level installable: the caller
        // cannot install, so it is reported as unavailable, and a caller that cancelled gets Cancelled.
        if (kind == M365FailureClass.Installable)
        {
            kind = callerCancelled ? M365FailureClass.Cancelled : M365FailureClass.Unavailable;
        }

        kind ??= entries.All(entry => entry.Class is M365FailureClass.Unavailable or M365FailureClass.Installable)
            ? M365FailureClass.Unavailable
            : entries[^1].Class == M365FailureClass.Timeout ? M365FailureClass.Timeout : M365FailureClass.Backend;
        return M365BrokerResults.Fail<T>(M365FailureText.Aggregate(kind.Value, entries));
    }

    private ValueTask<M365BrokerResult<M365BackendAvailability>> AvailabilityAsync(
        IM365TokenBroker backend, M365PassCap? cap, CancellationToken ct, bool inspect = false) =>
        M365BrokerDeadline.RunAsync(async token =>
            M365BrokerResults.Success<M365BackendAvailability>(inspect
                ? await backend.InspectAvailabilityAsync(token)
                : await backend.GetAvailabilityAsync(token)),
            timeouts.Call, time, ct, cap);

    private async ValueTask<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> ReadAccountsAsync(
        IM365TokenBroker backend, M365PassCap? cap, CancellationToken ct)
    {
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await M365BrokerDeadline.RunAsync(
            backend.ListAccountsAsync, timeouts.Call, time, ct, cap);
        return result.Value is { } accounts
            ? M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>(M365AccountSelection.Deduplicate(accounts))
            : result;
    }

    private void StartInstall(IM365TokenBroker backend)
    {
        if (!installing.TryAdd(backend.Name, 0))
        {
            return;
        }

        lock (installSync)
        {
            if (disposed)
            {
                installing.TryRemove(backend.Name, out _);
                return;
            }

            installTasks.RemoveWhere(task => task.IsCompleted);
            CancellationToken token = background.Token;
            installTasks.Add(Task.Run(() => InstallInBackgroundAsync(backend, token)));
        }
    }

    private async Task InstallInBackgroundAsync(IM365TokenBroker backend, CancellationToken token)
    {
        try
        {
            await backend.InstallInBackgroundAsync(installNotice, token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
        }
        finally
        {
            installing.TryRemove(backend.Name, out _);
        }
    }

    public void Dispose()
    {
        Task[] pending;
        lock (installSync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            pending = [.. installTasks];
            installTasks.Clear();
        }

        background.Cancel();
        if (pending.Length == 0)
        {
            background.Dispose();
        }
        else
        {
            _ = Task.WhenAll(pending).ContinueWith(
                static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                background,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private static M365BrokerResult<M365BrokerToken> WithBackend(
        M365BrokerResult<M365BrokerToken> result,
        string backend,
        string? homeAccountId,
        M365BrokerAccount? selected) =>
        result.Value is { } token
            ? M365BrokerResults.Success<M365BrokerToken>(new(
                token.Value,
                token.ExpiresAt,
                backend,
                selected?.Username,
                homeAccountId ?? token.HomeAccountId,
                selected is null ? null : TenantOf(selected),
                selected?.Environment))
            : result;

    private static string? TenantOf(M365BrokerAccount account)
    {
        string homeAccountId = account.HomeAccountId;
        int dot = homeAccountId.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < homeAccountId.Length)
        {
            return homeAccountId[(dot + 1)..];
        }

        return string.IsNullOrEmpty(account.Environment) ? null : account.Environment;
    }

    private enum PassKind { Accounts, Silent, Interactive }
}
