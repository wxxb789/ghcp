using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsOwnerOnlyFileStore : IOwnerOnlyFileStore
{
    private static readonly TimeSpan[] RenameRetryDelays =
    [
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(25),
        TimeSpan.FromMilliseconds(50),
    ];

    private const int ErrorSharingViolationHResult = unchecked((int)0x80070020);
    private const int ErrorLockViolationHResult = unchecked((int)0x80070021);
    private const int ErrorFileExistsHResult = unchecked((int)0x80070050);
    private const int ErrorAlreadyExistsHResult = unchecked((int)0x800700B7);

    private readonly TimeProvider _timeProvider;
    private readonly Action<int>? _onRenameRetry;

    public WindowsOwnerOnlyFileStore(TimeProvider timeProvider, Action<int>? onRenameRetry = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
        _onRenameRetry = onRenameRetry;
    }

    public void EnsureDirectory(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        DirectoryInfo info = Directory.CreateDirectory(directoryPath);
        EnsureProtectedDirectoryDacl(info, onRepairWarning: null);
    }

    public async Task<byte[]?> ReadAllBytesAsync(
        string filePath,
        Action<string>? onRepairWarning,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            EnsureProtectedDirectoryDacl(new DirectoryInfo(directory), onRepairWarning);
        }

        EnsureProtectedFileDacl(new FileInfo(filePath), onRepairWarning);
        return await File.ReadAllBytesAsync(filePath, cancellationToken);
    }

    public async Task WriteAtomicallyAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(writeContent);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            EnsureDirectory(directory);
        }

        string tempPath = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            };

            await using (var stream = new FileStream(tempPath, options))
            {
                await writeContent(stream, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            await MoveWithRetryAsync(tempPath, filePath, cancellationToken);
            EnsureProtectedFileDacl(new FileInfo(filePath), onRepairWarning: null);
        }
        finally
        {
            FileDeletion.TryDelete(tempPath);
        }
    }

    public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
        string filePath,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(writeContent);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            EnsureDirectory(directory);
        }

        string tempPath = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            };

            await using (var stream = new FileStream(tempPath, options))
            {
                await writeContent(stream, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(tempPath, filePath, overwrite: false);
            }
            catch (IOException ex) when (ex.HResult is ErrorFileExistsHResult or ErrorAlreadyExistsHResult)
            {
                return false;
            }

            EnsureProtectedFileDacl(new FileInfo(filePath), onRepairWarning: null);
            return true;
        }
        finally
        {
            FileDeletion.TryDelete(tempPath);
        }
    }

    public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(filePath))
        {
            return Task.CompletedTask;
        }

        File.Delete(filePath);
        return Task.CompletedTask;
    }

    private async Task MoveWithRetryAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < RenameRetryDelays.Length; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is IOException io && IsSharingViolation(io)))
            {
                Task delay = Task.Delay(RenameRetryDelays[attempt], _timeProvider, cancellationToken);
                _onRenameRetry?.Invoke(attempt);
                await delay;
            }
        }

        File.Move(sourcePath, destinationPath, overwrite: true);
    }

    private static bool IsSharingViolation(IOException ex) =>
        ex.HResult == ErrorSharingViolationHResult || ex.HResult == ErrorLockViolationHResult;

    private static void EnsureProtectedDirectoryDacl(DirectoryInfo directory, Action<string>? onRepairWarning)
    {
        DirectorySecurity security = directory.GetAccessControl();
        if (IsOwnerOnlyDacl(security))
        {
            return;
        }

        ApplyOwnerOnlyDirectoryDacl(directory);
        onRepairWarning?.Invoke(
            $"Repaired overly permissive Windows ACL on {directory.FullName} (restricted to current user and SYSTEM).");
    }

    private static void EnsureProtectedFileDacl(FileInfo file, Action<string>? onRepairWarning)
    {
        FileSecurity security = file.GetAccessControl();
        if (IsOwnerOnlyDacl(security))
        {
            return;
        }

        ApplyOwnerOnlyFileDacl(file);
        onRepairWarning?.Invoke(
            $"Repaired overly permissive Windows ACL on {file.FullName} (restricted to current user and SYSTEM).");
    }

    private static bool IsOwnerOnlyDacl(FileSystemSecurity security)
    {
        if (!security.AreAccessRulesProtected)
        {
            return false;
        }

        SecurityIdentifier currentUser = GetCurrentUserSid();
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null);

        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            typeof(SecurityIdentifier));

        bool hasCurrentUser = false;
        bool hasSystem = false;
        foreach (AuthorizationRule rawRule in rules)
        {
            if (rawRule is not FileSystemAccessRule rule)
            {
                return false;
            }

            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (rule.IdentityReference.Equals(currentUser))
            {
                hasCurrentUser = true;
            }
            else if (rule.IdentityReference.Equals(systemSid))
            {
                hasSystem = true;
            }
            else
            {
                return false;
            }
        }

        return hasCurrentUser && hasSystem;
    }

    private static void ApplyOwnerOnlyDirectoryDacl(DirectoryInfo directory)
    {
        SecurityIdentifier currentUser = GetCurrentUserSid();
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            currentUser,
            FileSystemRights.FullControl,
            inheritance,
            PropagationFlags.None,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            systemSid,
            FileSystemRights.FullControl,
            inheritance,
            PropagationFlags.None,
            AccessControlType.Allow));

        directory.SetAccessControl(security);
    }

    private static void ApplyOwnerOnlyFileDacl(FileInfo file)
    {
        SecurityIdentifier currentUser = GetCurrentUserSid();
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, domainSid: null);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        security.AddAccessRule(new FileSystemAccessRule(
            currentUser,
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            systemSid,
            FileSystemRights.FullControl,
            AccessControlType.Allow));

        file.SetAccessControl(security);
    }

    private static SecurityIdentifier GetCurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User
            ?? throw new InvalidOperationException("Could not resolve current Windows user SID.");
    }

}
