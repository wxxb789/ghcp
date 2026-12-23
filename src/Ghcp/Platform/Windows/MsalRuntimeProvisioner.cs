using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner : IMsalRuntimeProvisioner
{
    private readonly object sync = new();
    private readonly string appDirectory;
    private readonly Func<HttpClient> clientFactory;
    private readonly TimeProvider time;
    private readonly MsalRuntimeAbi abi;
    private readonly MsalRuntimePins.Entry pin;
    private readonly TimeSpan fetchTimeout;
    private readonly TimeSpan backoff;
    private readonly AuthenticodeVerifier.RevocationMode revocation;
    private readonly Uri? primaryFeed;
    private readonly Uri? fallbackFeed;
    private readonly Func<Uri, bool>? allowedRedirect;
    private readonly string packageSha256;
    private readonly int limit;
    private readonly Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier;
    private readonly Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory;
    private readonly Action? beforeCommit;
    private readonly CancellationTokenSource lifetime = new();
    private MsalRuntimeLoader? ownedLoader;
    private MsalRuntimeModule? module;
    private string? lastFailure;
    private long lastFailureTimestamp;
    private long stateGeneration;
    private int drainingInstalls;
    private volatile bool disposed;
    private int lifetimeDisposed;
    private int activeLoads;
    private InstallFlight? installFlight;
    private readonly List<InstallFlight> activeFlights = [];

    internal int ActiveInstalls
    {
        get
        {
            lock (sync)
            {
                return drainingInstalls;
            }
        }
    }

    internal MsalRuntimeProvisioner(
        string appDirectory,
        Func<HttpClient> clientFactory,
        TimeProvider time,
        MsalRuntimeAbi? abi = null,
        MsalRuntimePins.Entry? pin = null,
        TimeSpan? fetchTimeout = null,
        TimeSpan? backoff = null,
        AuthenticodeVerifier.RevocationMode revocation = AuthenticodeVerifier.RevocationMode.Online,
        Uri? primaryFeed = null,
        Uri? fallbackFeed = null,
        Func<Uri, bool>? allowedRedirect = null,
        string? packageSha256 = null,
        Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome>? verifier = null,
        Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory = null,
        Action? beforeCommit = null,
        int? limit = null)
    {
        this.appDirectory = Path.GetFullPath(appDirectory);
        this.clientFactory = clientFactory;
        this.time = time;
        this.abi = abi ?? MsalRuntimeNative.Instance;
        this.pin = pin ?? MsalRuntimePins.ForCurrentProcess;
        this.fetchTimeout = fetchTimeout ?? TimeSpan.FromSeconds(120);
        this.backoff = backoff ?? TimeSpan.FromMinutes(10);
        this.revocation = revocation;
        this.primaryFeed = primaryFeed;
        this.fallbackFeed = fallbackFeed;
        this.allowedRedirect = allowedRedirect;
        this.packageSha256 = packageSha256 ?? MsalRuntimePins.PackageSha256;
        this.limit = limit ?? 64 * 1024 * 1024;
        this.verifier = verifier ?? ((path, handle, mode, load) =>
            new AuthenticodeVerifier().Verify(handle, path, mode, load));
        this.loaderFactory = loaderFactory;
        this.beforeCommit = beforeCommit;
    }

    internal string NativeDirectory => Path.Combine(appDirectory, "native");

    internal string FinalPath => Path.Combine(
        NativeDirectory, "msalruntime", MsalRuntimePins.Version, pin.Rid, Path.GetFileName(pin.ZipPath));

    public M365BackendInstallState GetInstallState()
    {
        lock (sync)
        {
            if (module is { } loaded)
            {
                return new M365BackendInstallState(
                    M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true);
            }

            if (RunningFlight() is not null)
            {
                return new M365BackendInstallState(M365InstallKind.Installing);
            }

            if (lastFailure is { } failure && IsBackoffActive())
            {
                return new M365BackendInstallState(M365InstallKind.Failed, Cause: failure);
            }

            return new M365BackendInstallState(M365InstallKind.NotInstalled);
        }
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        StartInstallAsync(notice, honorBackoff: false, cancellationToken);

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) =>
        StartInstallAsync(notice, honorBackoff: true, cancellationToken);

    private ValueTask<M365BrokerResult<M365BackendInstallState>> StartInstallAsync(
        Action<string>? notice, bool honorBackoff, CancellationToken cancellationToken)
    {
        InstallFlight flight;
        FlightWaiter waiter;
        CancellationTokenRegistration registration;
        InstallFlight? cancelledFlight = null;
        CancellationTokenRegistration cancelledRegistration = default;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (module is { } loaded)
            {
                return ValueTask.FromResult(M365BrokerResults.Success<M365BackendInstallState>(
                    new M365BackendInstallState(M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true)));
            }

            if (honorBackoff && lastFailure is { } backoffFailure && IsBackoffActive())
            {
                return ValueTask.FromResult(M365BrokerResults.Fail<M365BackendInstallState>(
                    M365FailureClass.Unavailable, backoffFailure));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                // Never counted as a waiter and never the reason a flight (and its worker) starts.
                return ValueTask.FromCanceled<M365BrokerResult<M365BackendInstallState>>(cancellationToken);
            }

            bool startWorker = false;
            if (RunningFlight() is { } existing)
            {
                flight = existing;
                flight.Waiters++;
            }
            else
            {
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                flight = new InstallFlight(cancellation);
                flight.Waiters = 1;
                startWorker = true;
            }

            waiter = new FlightWaiter(this, flight);
            // Registered under the same gate as the waiter count and before the worker starts: there is
            // no window in which a cancelled caller is still counted, and no worker can begin its
            // directory prep or its download before the first waiter's cancellation callback is armed.
            registration = cancellationToken.Register(
                static state => ((FlightWaiter)state!).OnWaiterCancelled(),
                waiter,
                useSynchronizationContext: false);

            if (startWorker)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    // The registration ran while it was armed: the caller was already gone, so the flight
                    // never becomes the running install and no worker is started for it.
                    // Dispose outside the lock so we never deadlock with a concurrent cancellation callback.
                    cancelledRegistration = registration;
                    cancelledFlight = flight;
                }
                else
                {
                    drainingInstalls++;
                    installFlight = flight;
                    activeFlights.Add(flight);
                    stateGeneration++;
                    flight.Start(() => InstallCoreAsync(notice, flight, flight.Cancellation.Token));
                    AttachFlightCleanup(flight);
                }
            }
        }

        if (cancelledFlight is not null)
        {
            cancelledRegistration.Dispose();
            cancelledFlight.Cancellation.Dispose();
            return ValueTask.FromCanceled<M365BrokerResult<M365BackendInstallState>>(cancellationToken);
        }

        return WaitFlightAsync(waiter, registration, cancellationToken);
    }

    /// <summary>
    /// The flight a new caller may join. A flight whose task has already completed is detached: its
    /// terminal state (module, failure, backoff) is authoritative and a new request starts a fresh flight.
    /// </summary>
    private InstallFlight? RunningFlight() =>
        installFlight is { Completion.IsCompleted: false } flight ? flight : null;

    private void AttachFlightCleanup(InstallFlight flight)
    {
        _ = flight.Completion!.ContinueWith(
            static (_, state) =>
            {
                var (provisioner, completed) = ((MsalRuntimeProvisioner, InstallFlight))state!;
                lock (provisioner.sync)
                {
                    if (ReferenceEquals(provisioner.installFlight, completed))
                    {
                        provisioner.installFlight = null;
                    }

                    provisioner.activeFlights.Remove(completed);
                }

                completed.Cancellation.Dispose();
            },
            (this, flight),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<M365BrokerResult<M365BackendInstallState>> InstallCoreAsync(
        Action<string>? notice, InstallFlight flight, CancellationToken cancellationToken)
    {
        CancellationToken token = cancellationToken;
        MsalRuntimeInstallDirectories? heldDirectories = null;
        try
        {
            try
            {
                flight.ThrowIfCancelled(token);
                ObjectDisposedException.ThrowIf(disposed, this);
                string? cause = EnsureDirectories(out heldDirectories);
                if (cause is not null)
                {
                    SetFailureForFlight(flight, cause);
                    return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cause);
                }

                string finalPath = FinalPath;
                CleanStaleTemporaryFiles(Path.GetDirectoryName(finalPath)!);
                for (int existingAttempt = 0; existingAttempt < 2 && File.Exists(finalPath); existingAttempt++)
                {
                    try
                    {
                        flight.ThrowIfCancelled(token);
                        VerifyExisting(
                            finalPath, removeRejected: true, isAbandoned: () => flight.Abandoned,
                            commitRemoval: flight.TryCommit, cancellationToken: token);
                        flight.ThrowIfCancelled(token);
                        MsalRuntimeModule existing = Load(
                            finalPath, removeRejected: true, isAbandoned: () => flight.Abandoned,
                            commitRemoval: flight.TryCommit, cancellationToken: token);
                        if (flight.IsCancellationRequested)
                        {
                            ReleaseModule(existing);
                            throw new OperationCanceledException(token);
                        }

                        if (!PublishLoadedModule(existing, flight))
                        {
                            ReleaseModule(existing);
                            return PublishRejected();
                        }

                        return M365BrokerResults.Success<M365BackendInstallState>(
                            new M365BackendInstallState(M365InstallKind.Installed, existing.Path, existing.Version, Verified: true));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // If the existing file vanished while we raced with another flight or external cleanup,
                        // proceed to download and install fresh rather than failing with Unavailable + backoff.
                        if (!File.Exists(finalPath))
                        {
                            break;
                        }
                        else if (ex is not MsalRuntimeImageRejectedException rejected)
                        {
                            SetFailureForFlight(flight, ex.Message);
                            return M365BrokerResults.Fail<M365BackendInstallState>(
                                M365FailureClass.Unavailable, ex.Message);
                        }
                        else if (rejected.Replaced && existingAttempt == 0)
                        {
                            // Another process replaced the rejected file with a different file object:
                            // re-verify the replacement once instead of blaming a locked corrupt file.
                            continue;
                        }
                        else if (!rejected.Removed)
                        {
                            string locked = $"corrupt native file cannot be removed: {finalPath}";
                            SetFailureForFlight(flight, locked);
                            return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, locked);
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                string directory = Path.GetDirectoryName(finalPath)!;
                string packageTemp = Path.Combine(directory, $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}");
                string imageTemp = Path.Combine(directory, $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}");
                flight.ThrowIfCancelled(token);
                try
                {
                    using (var packageStream = new FileStream(
                        packageTemp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        flight.ThrowIfCancelled(token);
                        using HttpClient client = clientFactory();
                        var download = new MsalRuntimeDownload(
                            client, time, primaryFeed, fallbackFeed, allowedRedirect, fetchTimeout, packageSha256,
                            limit);
                        await download.FetchAsync(packageStream, notice, () => flight.Abandoned, token);
                        flight.ThrowIfCancelled(token);
                        await packageStream.FlushAsync(token);
                        flight.ThrowIfCancelled(token);
                        packageStream.Flush(flushToDisk: true);
                    }

                    flight.ThrowIfCancelled(token);

                    byte[] image;
                    using (var packageStream = new FileStream(
                        packageTemp, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.None))
                    {
                        image = await MsalRuntimePackage.ReadImageAsync(packageStream, pin, token);
                    }

                    flight.ThrowIfCancelled(token);
                    using (var imageStream = new FileStream(
                        imageTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        await imageStream.WriteAsync(image, token);
                        flight.ThrowIfCancelled(token);
                        await imageStream.FlushAsync(token);
                        flight.ThrowIfCancelled(token);
                        imageStream.Flush(flushToDisk: true);
                    }

                    flight.ThrowIfCancelled(token);
                    AuthenticodeVerifier.Outcome signature =
                        VerifyFile(imageTemp, load: false, isAbandoned: () => flight.Abandoned, cancellationToken: token);
                    if (signature.Warning)
                    {
                        notice?.Invoke("MSALRuntime signature warning: " + signature.Cause);
                    }

                    flight.ThrowIfCancelled(token);
                    ObjectDisposedException.ThrowIf(disposed, this);
                    // Last step before the commit gate; a test seam for racing a cancellation into the
                    // window between the cancellation check above and the final move.
                    beforeCommit?.Invoke();
                    bool available;
                    try
                    {
                        try
                        {
                            available = flight.TryCommit(
                                () => File.Move(imageTemp, finalPath, overwrite: false));
                        }
                        catch (IOException)
                        {
                            if (!File.Exists(finalPath))
                            {
                                throw;
                            }

                            available = true;
                            if (loaderFactory is not null)
                            {
                                flight.ThrowIfCancelled(token);
                                await VerifyExistingFinalAsync(finalPath, () => flight.Abandoned, token);
                            }
                        }
                    }
                    finally
                    {
                        FileDeletion.TryDelete(imageTemp);
                    }

                    if (!available)
                    {
                        // The last waiter abandoned the flight under the commit gate: the final file was
                        // never moved, so the cancelled install leaves nothing behind.
                        throw new OperationCanceledException(token);
                    }

                    flight.ThrowIfCancelled(token);
                    MsalRuntimeModule loaded = Load(
                        finalPath, isAbandoned: () => flight.Abandoned, cancellationToken: token);
                    if (!PublishLoadedModule(loaded, flight))
                    {
                        ReleaseModule(loaded);
                        return PublishRejected();
                    }

                    return M365BrokerResults.Success<M365BackendInstallState>(
                        new M365BackendInstallState(M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true));
                }
                finally
                {
                    FileDeletion.TryDelete(packageTemp);
                    FileDeletion.TryDelete(imageTemp);
                }
            }
            // Both last-waiter cancellation and disposal mark flight.Abandoned under CommitSync before
            // cancelling token off-thread, so classify refused commits as cancelled/disposed even when
            // the queued Cancel() has not run on this worker yet.
            catch (OperationCanceledException) when (token.IsCancellationRequested || disposed || flight.Abandoned)
            {
                string cancelled = disposed ? "MSALRuntime provisioner disposed" : "download cancelled";
                SetFailureForFlight(flight, cancelled);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cancelled);
            }
            catch (Exception ex)
            {
                string failure = ex.Message;
                SetFailureForFlight(flight, failure);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, failure);
            }
        }
        finally
        {
            heldDirectories?.Dispose();
            bool releaseLifetime = false;
            lock (sync)
            {
                drainingInstalls--;
                releaseLifetime = disposed && drainingInstalls == 0;
            }

            if (releaseLifetime)
            {
                DisposeLifetime();
            }
        }
    }

    private void VerifyExisting(
        string path, bool removeRejected = false, bool readOnly = false,
        Func<bool>? isAbandoned = null, Func<Action, bool>? commitRemoval = null,
        CancellationToken cancellationToken = default)
    {
        if (loaderFactory is not null)
        {
            VerifyFile(path, load: true, removeRejected, readOnly, isAbandoned, commitRemoval, cancellationToken);
        }
    }

    private AuthenticodeVerifier.Outcome VerifyFile(
        string path, bool load, bool removeRejected = false, bool readOnly = false,
        Func<bool>? isAbandoned = null, Func<Action, bool>? commitRemoval = null,
        CancellationToken cancellationToken = default)
    {
        MsalRuntimeLoader loader = BorrowLoader();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return loader.VerifyFile(
                path, pin, load, cancellationToken, removeRejected, readOnly, isAbandoned, commitRemoval);
        }
        finally
        {
            ReturnLoader();
        }
    }

    private async ValueTask VerifyExistingFinalAsync(
        string path, Func<bool>? isAbandoned, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                VerifyFile(path, load: true, isAbandoned: isAbandoned, cancellationToken: cancellationToken);
                return;
            }
            catch (InvalidOperationException ex) when (
                attempt < 100
                && ex.Message.Contains("could not open native file", StringComparison.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (isAbandoned?.Invoke() == true)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                await Task.Yield();
            }
        }
    }

    private MsalRuntimeModule Load(
        string path, bool removeRejected = false, bool readOnly = false,
        Func<bool>? isAbandoned = null, Func<Action, bool>? commitRemoval = null,
        CancellationToken cancellationToken = default)
    {
        if (loaderFactory is { } factory)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return factory(path, pin);
        }

        MsalRuntimeLoader loader = BorrowLoader();
        try
        {
            // Observed once the loader is acquired: a probe cancelled while it waited never maps the image.
            cancellationToken.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return loader.Load(
                path, MsalRuntimePins.Version, pin, cancellationToken, removeRejected, readOnly, isAbandoned, commitRemoval);
        }
        finally
        {
            ReturnLoader();
        }
    }

    private MsalRuntimeLoader BorrowLoader()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ownedLoader ??= new MsalRuntimeLoader(abi, fullVerifier: verifier, revocation: revocation);
            activeLoads++;
            return ownedLoader;
        }
    }

    private void ReturnLoader()
    {
        MsalRuntimeLoader? release = null;
        lock (sync)
        {
            activeLoads--;
            if (activeLoads == 0 && disposed && ownedLoader is { } loader)
            {
                ownedLoader = null;
                release = loader;
            }
        }

        release?.Dispose();
    }

    private bool PublishLoadedModule(MsalRuntimeModule loaded, InstallFlight? ownerFlight)
    {
        lock (sync)
        {
            if (disposed)
            {
                return false;
            }

            // A detached or cancelled flight must never publish over the current install state.
            if (ownerFlight is not null
                && (!ReferenceEquals(installFlight, ownerFlight) || ownerFlight.IsCancellationRequested))
            {
                return false;
            }

            PublishCore(loaded);
            return true;
        }
    }

    /// <summary>
    /// Publishes a cold-probe module, keeping whichever module was published first. A probe whose generation
    /// is stale, or a peer that already won, is discarded by the caller instead of replacing live state.
    /// </summary>
    private MsalRuntimeModule? PublishColdProbe(
        MsalRuntimeModule loaded, long generation, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            if (disposed)
            {
                return null;
            }

            // A probe whose cancellation won while it was loading never publishes, even though the
            // image was already mapped: the caller releases it and its handles instead.
            cancellationToken.ThrowIfCancellationRequested();
            if (module is { } existing)
            {
                return existing;
            }

            if (generation != stateGeneration)
            {
                return null;
            }

            PublishCore(loaded);
            return loaded;
        }
    }

    private void PublishCore(MsalRuntimeModule loaded)
    {
        module = loaded;
        lastFailure = null;
        stateGeneration++;
        if (loaderFactory is null)
        {
            ownedLoader?.Adopt(loaded);
            MsalRuntimeLoader.PublishProcessVerifiedPath(loaded.Path);
        }
    }

    private M365BrokerResult<M365BackendInstallState> PublishRejected()
    {
        lock (sync)
        {
            return disposed
                ? M365BrokerResults.Fail<M365BackendInstallState>(
                    M365FailureClass.Unavailable, "MSALRuntime provisioner disposed")
                : M365BrokerResults.Fail<M365BackendInstallState>(
                    M365FailureClass.Cancelled, "installation cancelled");
        }
    }

    private void ReleaseModule(MsalRuntimeModule loaded)
    {
        loaded.Handles?.Dispose();
        if (loaderFactory is null && loaded.Handle != 0)
        {
            _ = abi.FreeLibrary(loaded.Handle);
        }
    }

    private void DisposeLifetime()
    {
        if (Interlocked.Exchange(ref lifetimeDisposed, 1) == 0)
        {
            lifetime.Dispose();
        }
    }

    private bool IsBackoffActive() =>
        lastFailure is not null
        && time.GetElapsedTime(lastFailureTimestamp) < backoff;

    private void SetFailureForFlight(InstallFlight flight, string cause)
    {
        lock (sync)
        {
            // A detached cancelled flight drains in the background and must never mask or
            // overwrite the failure and backoff state of a newer flight.
            if (!ReferenceEquals(installFlight, flight))
            {
                return;
            }

            lastFailure = cause;
            lastFailureTimestamp = time.GetTimestamp();
            stateGeneration++;
        }
    }

    public void Dispose()
    {
        bool draining;
        MsalRuntimeLoader? loader = null;
        InstallFlight[] flightsToDrain;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;

            // Disposal takes part in the same commit arbitration as the last cancelled waiter: the
            // current flight is marked abandoned under its commit gate before the lifetime token can
            // cancel it, so a draining install can no longer place the final file once this returns.
            flightsToDrain = [.. activeFlights];
            foreach (InstallFlight current in flightsToDrain)
            {
                current.RequestAbandon();
            }

            draining = drainingInstalls > 0;
            if (activeLoads == 0)
            {
                loader = ownedLoader;
                ownedLoader = null;
            }
        }

        loader?.Dispose();

        // Arbitrate CommitSync OUTSIDE provisioner.sync so Dispose never holds provisioner.sync while
        // waiting on a file disposition/move inside TryCommit, including flights detached by LeaveFlight.
        foreach (InstallFlight current in flightsToDrain)
        {
            current.DrainCommit();
        }

        // Marking the flight abandoned above already refused its commit under the flight's own gate, so the
        // transport cancels only have to wake a worker: they are dispatched to the thread pool in one step
        // with the lifetime release, because a blocking native or HTTP cancellation callback must never
        // stall Dispose (nor skip the loader teardown above).
        QueueTeardown(flightsToDrain, release: !draining);
    }

    /// <summary>
    /// Runs the transport cancels and the lifetime release off the disposing thread, disposing the lifetime
    /// source only after its cancel ran so no draining install is ever left without its lifetime token.
    /// </summary>
    private void QueueTeardown(InstallFlight[] flights, bool release) =>
        ThreadPool.UnsafeQueueUserWorkItem(
            static state =>
            {
                var (owner, cancelledFlights, releaseLifetime) =
                    ((MsalRuntimeProvisioner, InstallFlight[], bool))state!;
                foreach (InstallFlight cancelledFlight in cancelledFlights)
                {
                    cancelledFlight.Cancel();
                }

                try
                {
                    owner.lifetime.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                if (releaseLifetime)
                {
                    owner.DisposeLifetime();
                }
            },
            (this, flights, release),
            preferLocal: false);
}
