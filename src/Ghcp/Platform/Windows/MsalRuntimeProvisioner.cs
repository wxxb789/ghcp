using System.Diagnostics;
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
    private readonly CancellationTokenSource lifetime = new();
    private MsalRuntimeLoader? ownedLoader;
    private MsalRuntimeModule? module;
    private string? lastFailure;
    private long lastFailureTimestamp;
    private bool installing;
    private volatile bool disposed;
    private int lifetimeDisposed;
    private int activeLoads;
    private InstallFlight? installFlight;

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

            if (installing)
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

    public async ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(CancellationToken cancellationToken)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (module is { } loaded)
            {
                return M365BrokerResults.Success(loaded);
            }

            if (installing)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Installable, "installation in progress");
            }

            if (lastFailure is { } backoffFailure && IsBackoffActive())
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, backoffFailure);
            }
        }

        string finalPath = FinalPath;
        if (!File.Exists(finalPath))
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Installable, "native library is not installed");
        }

        try
        {
            VerifyExisting(finalPath, removeRejected: true);
            MsalRuntimeModule loaded = Load(finalPath, removeRejected: true);
            if (!TryPublishModule(loaded))
            {
                ReleaseModule(loaded);
                return M365BrokerResults.Fail<MsalRuntimeModule>(
                    M365FailureClass.Unavailable, "MSALRuntime provisioner disposed");
            }

            return M365BrokerResults.Success(loaded);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetFailure(ex.Message);
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, ex.Message);
        }
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        InstallFlight flight;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (module is { } loaded)
            {
                return ValueTask.FromResult(M365BrokerResults.Success<M365BackendInstallState>(
                    new M365BackendInstallState(M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true)));
            }

            if (installFlight is { } existing && !existing.Task.IsCompleted)
            {
                flight = existing;
            }
            else
            {
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                flight = new InstallFlight(InstallCoreAsync(notice, cancellation.Token), cancellation);
                flight.Waiters++;
                installFlight = flight;
                AttachFlightCleanup(flight);
                return WaitFlightAsync(flight, cancellationToken);
            }

            flight.Waiters++;
        }

        return WaitFlightAsync(flight, cancellationToken);
    }

    private void AttachFlightCleanup(InstallFlight flight)
    {
        _ = flight.Task.ContinueWith(
            static (_, state) =>
            {
                var (provisioner, completed) = ((MsalRuntimeProvisioner, InstallFlight))state!;
                lock (provisioner.sync)
                {
                    if (ReferenceEquals(provisioner.installFlight, completed))
                    {
                        provisioner.installFlight = null;
                    }
                }

                completed.Cancellation.Dispose();
            },
            (this, flight),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async ValueTask<M365BrokerResult<M365BackendInstallState>> WaitFlightAsync(
        InstallFlight flight, CancellationToken cancellationToken)
    {
        bool released = false;
        try
        {
            return await flight.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            released = true;
            bool last;
            lock (sync)
            {
                last = --flight.Waiters == 0;
                if (last)
                {
                    flight.Cancel();
                }
            }

            if (last)
            {
                try
                {
                    return await flight.Task;
                }
                catch (Exception ex)
                {
                    return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, ex.Message);
                }
            }

            return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, "download cancelled");
        }
        finally
        {
            if (!released)
            {
                lock (sync)
                {
                    _ = --flight.Waiters;
                }
            }
        }
    }

    private async Task<M365BrokerResult<M365BackendInstallState>> InstallCoreAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        CancellationToken token = linked.Token;
        lock (sync)
        {
            installing = true;
        }

        try
        {
            try
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(disposed, this);
                string? cause = EnsureDirectories();
                if (cause is not null)
                {
                    SetFailure(cause);
                    return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cause);
                }

                string finalPath = FinalPath;
                CleanStaleTemporaryFiles(Path.GetDirectoryName(finalPath)!);
                if (File.Exists(finalPath))
                {
                    try
                    {
                        VerifyExisting(finalPath, removeRejected: true);
                        MsalRuntimeModule existing = Load(finalPath, removeRejected: true);
                        if (!TryPublishModule(existing))
                        {
                            ReleaseModule(existing);
                            return M365BrokerResults.Fail<M365BackendInstallState>(
                                M365FailureClass.Unavailable, "MSALRuntime provisioner disposed");
                        }

                        return M365BrokerResults.Success<M365BackendInstallState>(
                            new M365BackendInstallState(M365InstallKind.Installed, existing.Path, existing.Version, Verified: true));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (ex is not MsalRuntimeImageRejectedException rejected)
                        {
                            SetFailure(ex.Message);
                            return M365BrokerResults.Fail<M365BackendInstallState>(
                                M365FailureClass.Unavailable, ex.Message);
                        }

                        if (!rejected.Removed)
                        {
                            string locked = $"corrupt native file cannot be removed: {finalPath}";
                            SetFailure(locked);
                            return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, locked);
                        }
                    }
                }

                string directory = Path.GetDirectoryName(finalPath)!;
                string packageTemp = Path.Combine(directory, $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}");
                string imageTemp = Path.Combine(directory, $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}");
                try
                {
                    using (var packageStream = new FileStream(
                        packageTemp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        using HttpClient client = clientFactory();
                        var download = new MsalRuntimeDownload(
                            client, time, primaryFeed, fallbackFeed, allowedRedirect, fetchTimeout, packageSha256,
                            limit);
                        await download.FetchAsync(packageStream, notice, token);
                        await packageStream.FlushAsync(token);
                        packageStream.Flush(flushToDisk: true);
                    }

                    byte[] image;
                    using (var packageStream = new FileStream(
                        packageTemp, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.None))
                    {
                        image = await MsalRuntimePackage.ReadImageAsync(packageStream, pin, token);
                    }

                    using (var imageStream = new FileStream(
                        imageTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        await imageStream.WriteAsync(image, token);
                        await imageStream.FlushAsync(token);
                        imageStream.Flush(flushToDisk: true);
                    }

                    AuthenticodeVerifier.Outcome signature = VerifyFile(imageTemp, load: false);
                    if (signature.Warning)
                    {
                        notice?.Invoke("MSALRuntime signature warning: " + signature.Cause);
                    }

                    token.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(disposed, this);
                    try
                    {
                        File.Move(imageTemp, finalPath, overwrite: false);
                    }
                    catch (IOException)
                    {
                        if (!File.Exists(finalPath))
                        {
                            throw;
                        }

                        if (loaderFactory is not null)
                        {
                            await VerifyExistingFinalAsync(finalPath, token);
                        }
                    }
                    finally
                    {
                        FileDeletion.TryDelete(imageTemp);
                    }

                    MsalRuntimeModule loaded = Load(finalPath);
                    if (!TryPublishModule(loaded))
                    {
                        ReleaseModule(loaded);
                        return M365BrokerResults.Fail<M365BackendInstallState>(
                            M365FailureClass.Unavailable, "MSALRuntime provisioner disposed");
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
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                string cancelled = disposed ? "MSALRuntime provisioner disposed" : "download cancelled";
                SetFailure(cancelled);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cancelled);
            }
            catch (Exception ex)
            {
                string failure = ex.Message;
                SetFailure(failure);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, failure);
            }
        }
        finally
        {
            lock (sync)
            {
                installing = false;
            }
        }
    }

    private void VerifyExisting(string path, bool removeRejected = false)
    {
        if (loaderFactory is not null)
        {
            VerifyFile(path, load: true, removeRejected);
        }
    }

    private AuthenticodeVerifier.Outcome VerifyFile(string path, bool load, bool removeRejected = false)
    {
        MsalRuntimeLoader loader = BorrowLoader();
        try
        {
            return loader.VerifyFile(path, pin, load, removeRejected);
        }
        finally
        {
            ReturnLoader();
        }
    }

    private async ValueTask VerifyExistingFinalAsync(string path, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                VerifyFile(path, load: true);
                return;
            }
            catch (InvalidOperationException ex) when (
                attempt < 100
                && ex.Message.Contains("could not open native file", StringComparison.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }
    }

    private MsalRuntimeModule Load(string path, bool removeRejected = false)
    {
        if (loaderFactory is { } factory)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
            }

            return factory(path, pin);
        }

        MsalRuntimeLoader loader = BorrowLoader();
        try
        {
            return loader.Load(path, MsalRuntimePins.Version, pin, removeRejected);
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

    private bool TryPublishModule(MsalRuntimeModule loaded)
    {
        lock (sync)
        {
            if (disposed)
            {
                return false;
            }

            module = loaded;
            lastFailure = null;
            return true;
        }
    }

    private void ReleaseModule(MsalRuntimeModule loaded)
    {
        if (loaderFactory is null && loaded.Handle != 0)
        {
            _ = abi.FreeLibrary(loaded.Handle);
        }
    }

    private void CleanStaleTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(directory, ".tmp-*"))
        {
            try
            {
                if (!IsAbandonedTemporaryFile(path))
                {
                    continue;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                stream.Dispose();
                FileDeletion.TryDelete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private bool IsAbandonedTemporaryFile(string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path).AsSpan(5);
        int separator = name.IndexOf('-');
        if (separator <= 0 || !int.TryParse(name[..separator], out int pid) || pid <= 0
            || !Guid.TryParseExact(name[(separator + 1)..], "N", out _))
        {
            // Unknown names cannot belong to a current installer; leave recent files alone.
            return time.GetUtcNow() - File.GetLastWriteTimeUtc(path) > fetchTimeout;
        }

        if (pid == Environment.ProcessId)
        {
            return false;
        }

        try
        {
            using Process owner = Process.GetProcessById(pid);
            return owner.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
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

    private void SetFailure(string cause)
    {
        lock (sync)
        {
            lastFailure = cause;
            lastFailureTimestamp = time.GetTimestamp();
        }
    }

    public void Dispose()
    {
        Task<M365BrokerResult<M365BackendInstallState>>? flight;
        MsalRuntimeLoader? loader = null;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            flight = installFlight?.Task;
            if (activeLoads == 0)
            {
                loader = ownedLoader;
                ownedLoader = null;
            }
        }

        loader?.Dispose();
        lifetime.Cancel();
        if (flight is null || flight.IsCompleted)
        {
            DisposeLifetime();
        }
        else
        {
            _ = flight.ContinueWith(
                static (_, state) => ((MsalRuntimeProvisioner)state!).DisposeLifetime(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private sealed class InstallFlight(
        Task<M365BrokerResult<M365BackendInstallState>> task, CancellationTokenSource cancellation)
    {
        internal Task<M365BrokerResult<M365BackendInstallState>> Task { get; } = task;

        internal CancellationTokenSource Cancellation { get; } = cancellation;

        internal int Waiters;

        internal void Cancel()
        {
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
