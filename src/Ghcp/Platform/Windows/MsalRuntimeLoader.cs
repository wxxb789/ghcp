using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class MsalRuntimeLoader : IDisposable
{
    private const uint FileListDirectory = 0x00000001;
    private const uint FileReadAttributes = 0x00000080;
    private const uint ReadControl = 0x00020000;
    private const uint WriteDac = 0x00040000;
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint ShareRead = 0x00000001;
    private const uint ShareWrite = 0x00000002;
    private const uint ShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint AttributeDirectory = 0x00000010;
    private const uint AttributeReparsePoint = 0x00000400;
    private const uint VolumeNameGuid = 1;

    private static string? processVerifiedPath;
    private readonly MsalRuntimeAbi abi;
    private readonly Func<nint, string, AuthenticodeVerifier.Outcome> verify;
    private readonly Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome>? fullVerifier;
    private readonly AuthenticodeVerifier.RevocationMode revocation;
    private readonly Action? afterWalk;
    private readonly Action? afterLoad;
    private readonly Func<string, string, string?>? ancestorCheck;
    private readonly object sync = new();
    private readonly object handlesSync = new();
    private readonly List<nint> heldHandles = [];
    private string? verifiedPath;
    private bool disposed;
    private bool handlesClosed;

    internal MsalRuntimeLoader(
        MsalRuntimeAbi abi,
        Func<nint, string, AuthenticodeVerifier.Outcome>? verify = null,
        Action? afterWalk = null,
        Action? afterLoad = null,
        Func<string, string, string?>? ancestorCheck = null,
        Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome>? fullVerifier = null,
        AuthenticodeVerifier.RevocationMode revocation = AuthenticodeVerifier.RevocationMode.None)
    {
        this.abi = abi;
        this.verify = verify ?? ((handle, path) =>
            new AuthenticodeVerifier().Verify(handle, path, AuthenticodeVerifier.RevocationMode.None, load: true));
        this.fullVerifier = fullVerifier;
        this.revocation = revocation;
        this.afterWalk = afterWalk;
        this.afterLoad = afterLoad;
        this.ancestorCheck = ancestorCheck;
    }

    internal string? VerifiedPath
    {
        get
        {
            lock (sync)
            {
                return verifiedPath;
            }
        }
    }

    internal int HeldHandleCount
    {
        get
        {
            lock (handlesSync)
            {
                return heldHandles.Count;
            }
        }
    }

    internal static bool IsRuntimeLibraryName(string name) =>
        string.Equals(name, "msalruntime", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "msalruntime.dll", StringComparison.OrdinalIgnoreCase);

    internal MsalRuntimeModule Load(
        string absolutePath, string version, MsalRuntimePins.Entry pin, CancellationToken cancellationToken,
        bool removeRejected = false, bool readOnly = false, Func<bool>? isAbandoned = null,
        Func<Action, bool>? commitRemoval = null)
    {
        lock (sync)
        {
            // Observed under the loader lock: a probe that waited here behind another load and was
            // cancelled meanwhile never hashes, verifies or maps the image.
            ThrowIfCancelled(isAbandoned, cancellationToken);
            return LoadCore(absolutePath, version, pin, removeRejected, readOnly, isAbandoned, commitRemoval, cancellationToken);
        }
    }

    private MsalRuntimeModule LoadCore(
        string absolutePath, string version, MsalRuntimePins.Entry pin, bool removeRejected, bool readOnly,
        Func<bool>? isAbandoned, Func<Action, bool>? commitRemoval, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string fullPath = Path.GetFullPath(absolutePath);
        using NativeFile opened = OpenHeld(fullPath, readOnly);
        try
        {
            VerifyHash(opened.FileHandle, pin);
            ThrowIfCancelled(isAbandoned, cancellationToken);
            AuthenticodeVerifier.Outcome verified = VerifyHandle(fullPath, opened.FileHandle, load: true);
            if (!verified.Passed)
            {
                throw new MsalRuntimeImageRejectedException(
                    "MSALRuntime signature verification failed: " + verified.Cause);
            }
        }
        catch (MsalRuntimeImageRejectedException ex) when (removeRejected)
        {
            // If the flight or caller cancelled while verification ran, never delete or quarantine the
            // cached image: a newer flight may already be inspecting it.
            ThrowIfCancelled(isAbandoned, cancellationToken);
            MsalRuntimeFileIdentity identity = opened.Identity;
            opened.ReleaseFileHandle();
            RemovalOutcome outcome = RemoveUnderGate(identity, fullPath, commitRemoval, cancellationToken);
            throw new MsalRuntimeImageRejectedException(ex.Message, outcome.Removed, outcome.Replaced);
        }

        ThrowIfCancelled(isAbandoned, cancellationToken);

        // Only System32 may satisfy the image's static imports: adding the DLL load directory would let an
        // unverified sibling dropped next to the verified image be mapped as one of its dependencies.
        nint module = abi.LoadLibraryExW(fullPath, 0, MsalRuntimeAbi.LoadLibrarySearchSystem32);
        if (module == 0)
        {
            throw new InvalidOperationException("MSALRuntime load failed");
        }

        afterLoad?.Invoke();

        if (!VerifyModuleIdentity(module, opened.Identity))
        {
            abi.FreeLibrary(module);
            throw new InvalidOperationException("MSALRuntime path rejected: loaded module file identity mismatch");
        }

        verifiedPath = fullPath;
        return new MsalRuntimeModule(
            module, fullPath, version, new MsalRuntimeModuleHandles(abi, opened.TakeDirectories()));
    }

    /// <summary>Transfers an accepted module's directory handles into this loader for its remaining lifetime.</summary>
    internal void Adopt(MsalRuntimeModule module)
    {
        if (module.Handles is not { } handles)
        {
            return;
        }

        // Never blocks on verification I/O: adoption happens while a provisioner holds its own gate.
        lock (handlesSync)
        {
            if (!handlesClosed)
            {
                handles.TransferTo(heldHandles);
                return;
            }
        }

        handles.Dispose();
    }

    /// <summary>Publishes the process-wide resolver path only once a provisioner accepts the loaded module.</summary>
    internal static void PublishProcessVerifiedPath(string fullPath) =>
        Volatile.Write(ref processVerifiedPath, fullPath);

    /// <summary>
    /// Walks and holds the protected directory chain, opens one handle, hashes and verifies it. A read-only
    /// walk never writes the native directory DACL and never asks for the right to write it.
    /// </summary>
    internal AuthenticodeVerifier.Outcome VerifyFile(
        string absolutePath, MsalRuntimePins.Entry pin, bool load, CancellationToken cancellationToken,
        bool removeRejected = false, bool readOnly = false, Func<bool>? isAbandoned = null,
        Func<Action, bool>? commitRemoval = null)
    {
        lock (sync)
        {
            ThrowIfCancelled(isAbandoned, cancellationToken);
            return VerifyFileCore(absolutePath, pin, load, removeRejected, readOnly, isAbandoned, commitRemoval, cancellationToken);
        }
    }

    private AuthenticodeVerifier.Outcome VerifyFileCore(
        string absolutePath, MsalRuntimePins.Entry pin, bool load, bool removeRejected, bool readOnly,
        Func<bool>? isAbandoned, Func<Action, bool>? commitRemoval, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string fullPath = Path.GetFullPath(absolutePath);
        using NativeFile opened = OpenHeld(fullPath, readOnly);
        try
        {
            VerifyHash(opened.FileHandle, pin);
            ThrowIfCancelled(isAbandoned, cancellationToken);
            AuthenticodeVerifier.Outcome verified = VerifyHandle(fullPath, opened.FileHandle, load);
            if (!verified.Passed)
            {
                throw new MsalRuntimeImageRejectedException("signature verification failed: " + verified.Cause);
            }

            return verified;
        }
        catch (MsalRuntimeImageRejectedException ex) when (removeRejected)
        {
            // Same cancellation boundary on the verification-only path: an abandoned flight must not
            // remove or rename the cached file under a newer flight.
            ThrowIfCancelled(isAbandoned, cancellationToken);
            MsalRuntimeFileIdentity identity = opened.Identity;
            opened.ReleaseFileHandle();
            RemovalOutcome outcome = RemoveUnderGate(identity, fullPath, commitRemoval, cancellationToken);
            throw new MsalRuntimeImageRejectedException(ex.Message, outcome.Removed, outcome.Replaced);
        }
    }

    private RemovalOutcome RemoveUnderGate(
        MsalRuntimeFileIdentity identity,
        string fullPath,
        Func<Action, bool>? commitRemoval,
        CancellationToken cancellationToken)
    {
        if (commitRemoval is null)
        {
            return RemoveVerifiedHandle(identity, fullPath, commitRemoval: null, cancellationToken);
        }

        return RemoveVerifiedHandle(identity, fullPath, commitRemoval, cancellationToken);
    }

    private static void ThrowIfCancelled(Func<bool>? isAbandoned, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (isAbandoned?.Invoke() == true)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>
    /// Marks the exact verified file object for deletion by reopening the path and comparing its identity
    /// with the held verified handle, so a replacement at the same path is never deleted by an older rejection.
    /// A deletion the file system refuses (a mapped image, a share lock that permits rename only) falls back to
    /// renaming that same verified handle to <c>.bad-&lt;guid&gt;</c>: both paths name one file object, so a
    /// concurrent file at the same path is never moved by an older rejection.
    /// </summary>
    private RemovalOutcome RemoveVerifiedHandle(
        MsalRuntimeFileIdentity verified,
        string fullPath,
        Func<Action, bool>? commitRemoval,
        CancellationToken cancellationToken)
    {
        nint handle = abi.CreateFileW(
            fullPath, DeleteAccess, ShareRead | ShareWrite | ShareDelete, 0, OpenExisting, FlagOpenReparsePoint, 0);
        if (IsInvalidHandle(handle))
        {
            // If the file disappeared between releasing the read handle and reopening, it is already gone.
            if (!File.Exists(fullPath))
            {
                return new RemovalOutcome(Removed: true, Replaced: false);
            }

            // Another process verifying a freshly installed replacement opens with (GenericRead, ShareRead),
            // which refuses our DELETE reopen with ERROR_SHARING_VIOLATION. Probe the current file's identity
            // with attribute-only access (ReadAttributes) so a valid replacement is recognized instead of
            // being misclassified as a locked corrupt file.
            if (IsPathReplacedByDifferentIdentity(verified, fullPath))
            {
                return new RemovalOutcome(Removed: false, Replaced: true);
            }

            return new RemovalOutcome(Removed: false, Replaced: false);
        }

        try
        {
            if (!abi.GetFileInformationByHandle(handle, out MsalRuntimeAbi.ByHandleFileInfo current))
            {
                return new RemovalOutcome(Removed: false, Replaced: false);
            }

            if (!MsalRuntimeFileIdentity.Capture(abi, handle, current).Matches(verified))
            {
                // Another process or flight already replaced the rejected file with a different file object.
                return new RemovalOutcome(Removed: false, Replaced: true);
            }

            // Rename the verified handle to a unique `.bad-<guid>` quarantine name FIRST so `fullPath`
            // is vacated immediately and atomically even if another process holds a `FileShare.Delete`
            // handle (which would leave legacy `FileDispositionInfo` delete-pending), then mark that
            // same renamed handle for deletion so it cleans up as soon as all handles close.
            // If rename is refused (e.g. fake ABI or filesystem policy), fall back to direct disposition.
            bool VacateAndDelete()
            {
                if (abi.RenameByHandle(handle, $"{fullPath}.bad-{Guid.NewGuid():N}"))
                {
                    _ = abi.SetFileDisposition(handle, delete: true);
                    return true;
                }

                return abi.SetFileDisposition(handle, delete: true);
            }

            if (commitRemoval is null)
            {
                bool removed = VacateAndDelete();
                return new RemovalOutcome(Removed: removed, Replaced: false);
            }

            // Keep CreateFileW and GetFileInformationByHandle OUTSIDE CommitSync; include closing the
            // handle inside CommitSync so `fullPath` is completely vacated before DrainCommit() returns.
            bool committedRemoved = false;
            if (!commitRemoval(() =>
                {
                    committedRemoved = VacateAndDelete();
                    if (committedRemoved)
                    {
                        abi.CloseHandle(handle);
                        handle = 0;
                    }
                }))
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return new RemovalOutcome(Removed: committedRemoved, Replaced: false);
        }
        finally
        {
            if (handle != 0)
            {
                abi.CloseHandle(handle);
            }
        }
    }

    private readonly record struct RemovalOutcome(bool Removed, bool Replaced);

    private bool IsPathReplacedByDifferentIdentity(MsalRuntimeFileIdentity verified, string fullPath)
    {
        nint probe = abi.CreateFileW(
            fullPath, FileReadAttributes, ShareRead | ShareWrite | ShareDelete, 0, OpenExisting, FlagOpenReparsePoint, 0);
        if (IsInvalidHandle(probe))
        {
            return false;
        }

        try
        {
            return abi.GetFileInformationByHandle(probe, out MsalRuntimeAbi.ByHandleFileInfo current)
                && !MsalRuntimeFileIdentity.Capture(abi, probe, current).Matches(verified);
        }
        finally
        {
            abi.CloseHandle(probe);
        }
    }

    private NativeFile OpenHeld(string fullPath, bool readOnly)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (MsalRuntimePathSecurity.CheckLocalVolume(abi, fullPath, root ?? "") is { } volumeError)
        {
            throw new InvalidOperationException(volumeError);
        }

        string rootPath = root ?? throw new InvalidOperationException("MSALRuntime path rejected: non-local native path");
        string currentUser = MsalRuntimePathSecurity.CurrentUserSid();
        string appDirectory = Path.GetFullPath(Path.Combine(fullPath, "..", "..", "..", "..", ".."));
        string nativeDirectory = Path.Combine(appDirectory, "native");
        string relativeToRoot = fullPath[rootPath.Length..];
        string[] segments = relativeToRoot.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var directories = new List<(string Path, bool Hold)> { (rootPath, false) };
        string current = rootPath;
        for (int index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            bool hold = IsSameOrBelow(current, nativeDirectory);
            directories.Add((current, hold));
        }

        if (!IsSameOrBelow(fullPath, nativeDirectory))
        {
            throw new InvalidOperationException("MSALRuntime path rejected: native file is outside the native directory");
        }

        var walked = new List<nint>();
        nint fileHandle = 0;
        try
        {
            nint nativeDirectoryHandle = 0;
            foreach ((string directory, bool hold) in directories)
            {
                uint share = hold ? ShareRead | ShareWrite : ShareRead | ShareWrite | ShareDelete;
                // Deleting or renaming a held directory is only denied while the handle carries
                // FILE_LIST_DIRECTORY; attribute-only access does not take part in the sharing check.
                // A read-only walk never asks for the right to write the DACL it only verifies.
                uint access = hold
                    ? FileListDirectory | FileReadAttributes | ReadControl | (readOnly ? 0 : WriteDac)
                    : FileReadAttributes | ReadControl;
                nint handle = abi.CreateFileW(
                    directory, access, share, 0, OpenExisting,
                    FlagBackupSemantics | FlagOpenReparsePoint, 0);
                if (hold && IsInvalidHandle(handle))
                {
                    handle = abi.CreateFileW(
                        directory, FileListDirectory | FileReadAttributes | ReadControl, share, 0, OpenExisting,
                        FlagBackupSemantics | FlagOpenReparsePoint, 0);
                }

                if (IsInvalidHandle(handle))
                {
                    throw new InvalidOperationException($"MSALRuntime path rejected: could not open component {directory}");
                }

                if (!abi.GetFileInformationByHandle(handle, out MsalRuntimeAbi.ByHandleFileInfo information))
                {
                    abi.CloseHandle(handle);
                    throw new InvalidOperationException($"MSALRuntime path rejected: could not read component {directory}");
                }

                if ((information.FileAttributes & AttributeReparsePoint) != 0)
                {
                    abi.CloseHandle(handle);
                    throw new InvalidOperationException($"MSALRuntime path rejected: reparse point in native path: {directory}");
                }

                CheckComponent(directory, hold, readOnly, handle, currentUser);

                if (hold)
                {
                    walked.Add(handle);
                    if (string.Equals(directory, nativeDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        nativeDirectoryHandle = handle;
                    }
                }
                else
                {
                    abi.CloseHandle(handle);
                }
            }

            if (nativeDirectoryHandle == 0)
            {
                throw new InvalidOperationException("MSALRuntime path rejected: native directory was not walked");
            }

            afterWalk?.Invoke();

            fileHandle = abi.CreateFileW(
                fullPath, GenericRead, ShareRead, 0, OpenExisting,
                FlagOpenReparsePoint, 0);
            if (IsInvalidHandle(fileHandle))
            {
                fileHandle = 0;
                throw new InvalidOperationException($"MSALRuntime path rejected: could not open native file {fullPath}");
            }

            if (!abi.GetFileInformationByHandle(fileHandle, out MsalRuntimeAbi.ByHandleFileInfo fileInformation))
            {
                throw new InvalidOperationException("MSALRuntime path rejected: could not read native file identity");
            }

            if ((fileInformation.FileAttributes & (AttributeReparsePoint | AttributeDirectory)) != 0)
            {
                throw new InvalidOperationException("MSALRuntime path rejected: native file is a reparse point or directory");
            }

            VerifyFinalPath(nativeDirectoryHandle, fileHandle, nativeDirectory, fullPath);
            var opened = new NativeFile(
                abi, walked, fileHandle, MsalRuntimeFileIdentity.Capture(abi, fileHandle, fileInformation));
            walked = [];
            fileHandle = 0;
            return opened;
        }
        catch
        {
            if (!IsInvalidHandle(fileHandle))
            {
                abi.CloseHandle(fileHandle);
            }

            for (int index = walked.Count - 1; index >= 0; index--)
            {
                abi.CloseHandle(walked[index]);
            }

            throw;
        }
    }

    /// <summary>
    /// Checks one walked component. A read-only walk verifies the native directory and never writes its
    /// DACL: an unsafe descriptor is a rejected image, because installing is the only way to repair it,
    /// while an owner that is not this user stays a path rejection no install can repair.
    /// </summary>
    private void CheckComponent(string directory, bool hold, bool readOnly, nint handle, string currentUser)
    {
        if (hold && readOnly)
        {
            if (MsalRuntimePathSecurity.CheckNativeDirectoryOwner(abi, handle, directory, currentUser) is { } owner)
            {
                abi.CloseHandle(handle);
                throw new InvalidOperationException(owner);
            }

            if (MsalRuntimePathSecurity.CheckNativeDirectoryDacl(abi, handle, directory, currentUser) is { } dacl)
            {
                abi.CloseHandle(handle);
                throw new MsalRuntimeImageRejectedException(dacl);
            }

            return;
        }

        string? securityError = hold
            ? MsalRuntimePathSecurity.CheckAndRepairNativeDirectory(abi, handle, directory, currentUser)
            : AncestorError(directory, handle, currentUser);
        if (securityError is not null)
        {
            abi.CloseHandle(handle);
            throw new InvalidOperationException(securityError);
        }
    }

    private string? AncestorError(string directory, nint handle, string currentUser) =>
        ancestorCheck is { } check
            ? check(directory, currentUser)
            : MsalRuntimePathSecurity.CheckHandleAncestor(abi, handle, directory, currentUser);

    private AuthenticodeVerifier.Outcome VerifyHandle(string fullPath, nint fileHandle, bool load) =>
        fullVerifier is { } external
            ? external(fullPath, fileHandle, revocation, load)
            : verify(fileHandle, fullPath);

    internal nint ResolveLibrary(string libraryName)
    {
        if (!IsRuntimeLibraryName(libraryName))
        {
            return 0;
        }

        string? path;
        lock (sync)
        {
            path = verifiedPath;
        }

        return ResolveWith(abi, path)
            ?? throw new DllNotFoundException("msalruntime is not installed or verified.");
    }

    internal static nint ResolveForProcess(string libraryName)
    {
        if (!IsRuntimeLibraryName(libraryName))
        {
            return 0;
        }

        return ResolveWith(MsalRuntimeNative.Instance, Volatile.Read(ref processVerifiedPath))
            ?? throw new DllNotFoundException("msalruntime is not installed or verified.");
    }

    private static nint? ResolveWith(MsalRuntimeAbi abi, string? path)
    {
        if (path is null || !abi.GetModuleHandleExW(0, path, out nint module) || module == 0)
        {
            return null;
        }

        return module;
    }

    private static void VerifyHash(nint fileHandle, MsalRuntimePins.Entry pin)
    {
        using var safe = new SafeFileHandleFactory(fileHandle);
        using var stream = new FileStream(safe.Handle, FileAccess.Read, bufferSize: 64 * 1024, isAsync: false);
        // The pinned length is checked before hashing so an oversized or truncated image never reaches the
        // hash loop at all, and stays rejected even if its bytes happen to collide with the pin.
        if (stream.Length != pin.Length)
        {
            throw new MsalRuntimeImageRejectedException("MSALRuntime image pin mismatch");
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(pin.FileSha256, StringComparison.Ordinal))
        {
            throw new MsalRuntimeImageRejectedException("MSALRuntime image pin mismatch");
        }
    }

    private void VerifyFinalPath(nint nativeDirectoryHandle, nint fileHandle, string nativeDirectory, string fullPath)
    {
        string nativeFinal = FinalPath(nativeDirectoryHandle);
        string fileFinal = FinalPath(fileHandle);
        string relative = Path.GetRelativePath(nativeDirectory, fullPath).Replace('/', '\\');
        string expected = nativeFinal.TrimEnd('\\') + "\\" + relative;
        if (!string.Equals(fileFinal, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("MSALRuntime path rejected: final path mismatch");
        }
    }

    private string FinalPath(nint handle)
    {
        unsafe
        {
            var buffer = new char[32768];
            fixed (char* pointer = buffer)
            {
                uint length = abi.GetFinalPathNameByHandleW(handle, pointer, (uint)buffer.Length, VolumeNameGuid);
                if (length == 0 || length >= buffer.Length)
                {
                    throw new InvalidOperationException("MSALRuntime path rejected: final path unavailable");
                }

                return new string(pointer, 0, (int)length);
            }
        }
    }

    private bool VerifyModuleIdentity(nint module, MsalRuntimeFileIdentity held)
    {
        unsafe
        {
            var buffer = new char[32768];
            fixed (char* pointer = buffer)
            {
                uint length = abi.GetModuleFileNameW(module, pointer, (uint)buffer.Length);
                if (length == 0 || length >= buffer.Length)
                {
                    return false;
                }

                string modulePath = new string(pointer, 0, (int)length);
                nint moduleFile = abi.CreateFileW(
                    modulePath, FileReadAttributes, ShareRead | ShareWrite | ShareDelete, 0, OpenExisting,
                    FlagOpenReparsePoint, 0);
                if (IsInvalidHandle(moduleFile))
                {
                    return false;
                }

                try
                {
                    if (!abi.GetFileInformationByHandle(moduleFile, out MsalRuntimeAbi.ByHandleFileInfo loaded))
                    {
                        return false;
                    }

                    return MsalRuntimeFileIdentity.Capture(abi, moduleFile, loaded).Matches(held);
                }
                finally
                {
                    abi.CloseHandle(moduleFile);
                }
            }
        }
    }

    private static bool IsSameOrBelow(string path, string root)
    {
        string normalizedPath = Path.GetFullPath(path);
        string normalizedRoot = Path.GetFullPath(root);
        return normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith(normalizedRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInvalidHandle(nint handle) => handle == 0 || handle == -1;

    public void Dispose()
    {
        nint[] pending;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        lock (handlesSync)
        {
            handlesClosed = true;
            pending = [.. heldHandles];
            heldHandles.Clear();
        }

        for (int index = pending.Length - 1; index >= 0; index--)
        {
            abi.CloseHandle(pending[index]);
        }
    }

    private sealed class SafeFileHandleFactory : IDisposable
    {
        internal SafeFileHandleFactory(nint handle)
        {
            Handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(handle, ownsHandle: false);
        }

        internal Microsoft.Win32.SafeHandles.SafeFileHandle Handle { get; }

        public void Dispose() => Handle.Dispose();
    }

    private sealed class NativeFile : IDisposable
    {
        private readonly MsalRuntimeAbi abi;
        private readonly List<nint> directories;

        internal NativeFile(
            MsalRuntimeAbi abi, List<nint> directories, nint fileHandle, MsalRuntimeFileIdentity identity)
        {
            this.abi = abi;
            this.directories = directories;
            FileHandle = fileHandle;
            Identity = identity;
        }

        internal nint FileHandle { get; private set; }

        internal MsalRuntimeFileIdentity Identity { get; }

        internal void ReleaseFileHandle()
        {
            if (FileHandle != 0)
            {
                abi.CloseHandle(FileHandle);
                FileHandle = 0;
            }
        }

        internal nint[] TakeDirectories()
        {
            nint[] taken = [.. directories];
            directories.Clear();
            return taken;
        }

        public void Dispose()
        {
            ReleaseFileHandle();

            for (int index = directories.Count - 1; index >= 0; index--)
            {
                abi.CloseHandle(directories[index]);
            }

            directories.Clear();
        }
    }
}
