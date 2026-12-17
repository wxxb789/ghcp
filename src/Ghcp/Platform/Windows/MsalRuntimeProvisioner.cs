using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class MsalRuntimeProvisioner : IMsalRuntimeProvisioner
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
    private readonly Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier;
    private readonly Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory;
    private MsalRuntimeLoader? ownedLoader;
    private MsalRuntimeModule? module;
    private string? lastFailure;
    private long lastFailureTimestamp;
    private bool installing;
    private bool disposed;
    private Task<M365BrokerResult<M365BackendInstallState>>? installFlight;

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
        Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory = null)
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
            VerifyFile(finalPath, load: true);
            MsalRuntimeModule loaded = Load(finalPath);
            lock (sync)
            {
                module = loaded;
                lastFailure = null;
            }

            return M365BrokerResults.Success(loaded);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string cause = ex.Message;
            RemoveCorruptFile(finalPath);
            SetFailure(cause);
            return M365BrokerResults.Fail<MsalRuntimeModule>(M365FailureClass.Unavailable, cause);
        }
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        Task<M365BrokerResult<M365BackendInstallState>> flight;
        bool owner = false;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (module is { } loaded)
            {
                return ValueTask.FromResult(M365BrokerResults.Success<M365BackendInstallState>(
                    new M365BackendInstallState(M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true)));
            }

            if (installFlight is { } existing)
            {
                flight = existing;
            }
            else
            {
                flight = InstallCoreAsync(notice, cancellationToken);
                installFlight = flight;
                owner = true;
            }
        }

        return WaitFlightAsync(flight, owner);
    }

    private async ValueTask<M365BrokerResult<M365BackendInstallState>> WaitFlightAsync(
        Task<M365BrokerResult<M365BackendInstallState>> flight, bool owner)
    {
        try
        {
            return await flight;
        }
        finally
        {
            if (owner)
            {
                lock (sync)
                {
                    if (ReferenceEquals(installFlight, flight))
                    {
                        installFlight = null;
                    }
                }
            }
        }
    }

    private async Task<M365BrokerResult<M365BackendInstallState>> InstallCoreAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            installing = true;
        }

        try
        {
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
                    VerifyFile(finalPath, load: true);
                    MsalRuntimeModule existing = Load(finalPath);
                    lock (sync)
                    {
                        module = existing;
                        lastFailure = null;
                    }

                    return M365BrokerResults.Success<M365BackendInstallState>(
                        new M365BackendInstallState(M365InstallKind.Installed, existing.Path, existing.Version, Verified: true));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (!RemoveCorruptFile(finalPath))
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
                        client, time, primaryFeed, fallbackFeed, allowedRedirect, fetchTimeout, packageSha256);
                    await download.FetchAsync(packageStream, notice, cancellationToken);
                    await packageStream.FlushAsync(cancellationToken);
                    packageStream.Flush(flushToDisk: true);
                }

                byte[] image;
                using (var packageStream = new FileStream(
                    packageTemp, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.None))
                {
                    image = await MsalRuntimePackage.ReadImageAsync(packageStream, pin, cancellationToken);
                }

                using (var imageStream = new FileStream(
                    imageTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await imageStream.WriteAsync(image, cancellationToken);
                    await imageStream.FlushAsync(cancellationToken);
                    imageStream.Flush(flushToDisk: true);
                }

                AuthenticodeVerifier.Outcome signature = VerifyFile(imageTemp, load: false);
                if (signature.Warning)
                {
                    notice?.Invoke("MSALRuntime signature warning: " + signature.Cause);
                }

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

                    await VerifyExistingFinalAsync(finalPath, cancellationToken);
                }
                finally
                {
                    FileDeletion.TryDelete(imageTemp);
                }

                MsalRuntimeModule loaded = Load(finalPath);
                lock (sync)
                {
                    module = loaded;
                    lastFailure = null;
                }

                return M365BrokerResults.Success<M365BackendInstallState>(
                    new M365BackendInstallState(M365InstallKind.Installed, loaded.Path, loaded.Version, Verified: true));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                const string cancelled = "download cancelled";
                SetFailure(cancelled);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, cancelled);
            }
            catch (Exception ex)
            {
                string failure = ex.Message;
                SetFailure(failure);
                return M365BrokerResults.Fail<M365BackendInstallState>(M365FailureClass.Unavailable, failure);
            }
            finally
            {
                FileDeletion.TryDelete(packageTemp);
                FileDeletion.TryDelete(imageTemp);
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

    private AuthenticodeVerifier.Outcome VerifyFile(string path, bool load)
    {
        VerifyFileHash(path);
        nint handle = abi.CreateFileW(path, 0x80000000, 0x00000001, 0, 3, 0, 0);
        if (handle == 0 || handle == -1)
        {
            throw new InvalidOperationException("MSALRuntime native file could not be opened for verification");
        }

        try
        {
            AuthenticodeVerifier.Outcome outcome = verifier(path, handle, revocation, load);
            if (!outcome.Passed)
            {
                throw new InvalidOperationException("signature verification failed: " + outcome.Cause);
            }

            return outcome;
        }
        finally
        {
            abi.CloseHandle(handle);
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
                && ex.InnerException is IOException io
                && (io.HResult & 0xFFFF) is 32 or 33)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }
    }

    private void VerifyFileHash(string path)
    {
        byte[] buffer = new byte[64 * 1024];
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.SequentialScan);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }

            if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(pin.FileSha256, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("MSALRuntime image pin mismatch");
            }
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("could not read native file: " + ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException("could not read native file: " + ex.Message, ex);
        }
    }

    private MsalRuntimeModule Load(string path)
    {
        if (loaderFactory is { } factory)
        {
            return factory(path, pin);
        }

        MsalRuntimeLoader loader;
        lock (sync)
        {
            ownedLoader ??= new MsalRuntimeLoader(abi);
            loader = ownedLoader;
        }

        MsalRuntimeModule loaded = loader.Load(path, MsalRuntimePins.Version, pin);
        return loaded;
    }

    private string? EnsureDirectories()
    {
        try
        {
            Directory.CreateDirectory(appDirectory);
            string native = NativeDirectory;
            string[] chain =
            [
                native,
                Path.Combine(native, "msalruntime"),
                Path.Combine(native, "msalruntime", MsalRuntimePins.Version),
                Path.GetDirectoryName(FinalPath)!,
            ];
            string currentUser = MsalRuntimePathSecurity.CurrentUserSid();
            foreach (string directory in chain)
            {
                if (MsalRuntimePathSecurity.IsReparsePoint(directory))
                {
                    return $"MSALRuntime path rejected: reparse point in native path: {directory}";
                }

                if (Directory.Exists(directory))
                {
                    string sddl = MsalRuntimePathSecurity.ReadDirectorySddl(directory);
                    MsalRuntimePathSecurity.Descriptor descriptor = MsalRuntimePathSecurity.ParseSddl(sddl);
                    if (!string.Equals(descriptor.Owner, currentUser, StringComparison.OrdinalIgnoreCase))
                    {
                        return $"MSALRuntime path rejected: native directory is owned by another principal: {directory}";
                    }

                    if (!MsalRuntimePathSecurity.IsNativeDirectoryTrusted(sddl, currentUser))
                    {
                        MsalRuntimePathSecurity.ApplyProtectedDirectoryDacl(directory, currentUser);
                    }
                }
                else
                {
                    Directory.CreateDirectory(directory);
                    MsalRuntimePathSecurity.ApplyProtectedDirectoryDacl(directory, currentUser);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.AccessControl.PrivilegeNotHeldException)
        {
            return "native directory could not be prepared: " + ex.Message;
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

    private static bool RemoveCorruptFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        try
        {
            File.Move(path, path + ".bad-" + Guid.NewGuid().ToString("N"), overwrite: false);
            return true;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return false;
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
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            ownedLoader?.Dispose();
            ownedLoader = null;
        }
    }
}
