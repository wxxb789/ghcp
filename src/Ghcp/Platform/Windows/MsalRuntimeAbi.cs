using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

internal abstract class MsalRuntimeAbi
{
    internal const uint LoadLibrarySearchSystem32 = 0x00000800;

    internal virtual nint Startup() => throw Unsupported();

    internal virtual void Shutdown() => throw Unsupported();

    internal virtual void SetIsPiiEnabled(int enabled) => throw Unsupported();

    internal virtual nint CreateAuthParameters(string clientId, string authority, out nint authParameters)
    {
        authParameters = 0;
        throw Unsupported();
    }

    internal virtual nint SetRequestedScopes(nint authParameters, string scopes) => throw Unsupported();

    internal virtual nint SetRedirectUri(nint authParameters, string redirectUri) => throw Unsupported();

    internal virtual nint SetAdditionalParameter(nint authParameters, string key, string value) => throw Unsupported();

    internal virtual nint ReleaseAuthParameters(nint authParameters) => throw Unsupported();

    internal virtual nint DiscoverAccountsAsync(
        string? clientId, string? correlationId, nint callback, nint callbackData, out nint asyncHandle)
    {
        asyncHandle = 0;
        throw Unsupported();
    }

    internal virtual nint GetDiscoverAccountsAt(nint result, int index, out nint account)
    {
        account = 0;
        throw Unsupported();
    }

    internal virtual nint GetDiscoverAccountsError(nint result, out nint error)
    {
        error = 0;
        throw Unsupported();
    }

    internal virtual nint ReleaseDiscoverAccountsResult(nint result) => throw Unsupported();

    internal virtual nint SignInSilentlyAsync(
        nint authParameters, string? correlationId, nint callback, nint callbackData, out nint asyncHandle)
    {
        asyncHandle = 0;
        throw Unsupported();
    }

    internal virtual nint AcquireTokenSilentlyAsync(
        nint authParameters, string? correlationId, nint account, nint callback, nint callbackData, out nint asyncHandle)
    {
        asyncHandle = 0;
        throw Unsupported();
    }

    internal virtual nint SignInInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, string? accountHint, nint callback, nint callbackData,
        out nint asyncHandle)
    {
        asyncHandle = 0;
        throw Unsupported();
    }

    internal virtual nint AcquireTokenInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, nint account, nint callback, nint callbackData,
        out nint asyncHandle)
    {
        asyncHandle = 0;
        throw Unsupported();
    }

    internal virtual nint ReleaseAsyncHandle(nint asyncHandle) => throw Unsupported();

    internal virtual nint CancelAsyncOperation(nint asyncHandle) => throw Unsupported();

    internal virtual nint GetError(nint authResult, out nint error)
    {
        error = 0;
        throw Unsupported();
    }

    internal virtual unsafe nint GetAccessToken(nint authResult, char* accessToken, int* bufferSize) => throw Unsupported();

    internal virtual unsafe nint GetExpiresOn(nint authResult, long* accessTokenExpirationTime) => throw Unsupported();

    internal virtual unsafe nint GetGrantedScopes(nint authResult, char* grantedScopes, int* bufferSize) => throw Unsupported();

    internal virtual nint GetAccount(nint authResult, out nint account)
    {
        account = 0;
        throw Unsupported();
    }

    internal virtual nint ReleaseAuthResult(nint authResult) => throw Unsupported();

    internal virtual unsafe nint GetHomeAccountId(nint account, char* homeAccountId, int* bufferSize) => throw Unsupported();

    internal virtual unsafe nint GetUserName(nint account, char* userName, int* bufferSize) => throw Unsupported();

    internal virtual unsafe nint GetEnvironment(nint account, char* environment, int* bufferSize) => throw Unsupported();

    internal virtual nint ReleaseAccount(nint account) => throw Unsupported();

    internal virtual unsafe nint GetStatus(nint error, int* responseStatus) => throw Unsupported();

    internal virtual unsafe nint GetErrorCode(nint error, long* responseErrorCode) => throw Unsupported();

    internal virtual unsafe nint GetTag(nint error, int* responseErrorTag) => throw Unsupported();

    internal virtual unsafe nint GetContext(nint error, char* context, int* bufferSize) => throw Unsupported();

    internal virtual int ReleaseError(nint error) => throw Unsupported();

    internal virtual nint LoadLibraryExW(string path, nint file, uint flags) => throw Unsupported();

    internal virtual bool FreeLibrary(nint module) => throw Unsupported();

    internal virtual bool GetModuleHandleExW(uint flags, string name, out nint module)
    {
        module = 0;
        throw Unsupported();
    }

    internal virtual unsafe uint GetModuleFileNameW(nint module, char* buffer, uint size) => throw Unsupported();

    internal virtual nint CreateFileW(
        string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template) =>
        throw Unsupported();

    internal virtual bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information)
    {
        information = default;
        throw Unsupported();
    }

    /// <summary>
    /// Reads <c>FILE_ID_INFO</c>. Returns false where the file system rejects it (FAT32 and friends), so
    /// the caller can fall back to the legacy 64-bit index of <see cref="GetFileInformationByHandle"/>.
    /// </summary>
    internal virtual bool GetFileIdInfo(nint handle, out FileIdInfo info)
    {
        info = default;
        return false;
    }

    internal virtual bool SetFileDisposition(nint handle, bool delete) => throw Unsupported();

    /// <summary>
    /// Renames the file object <paramref name="handle"/> refers to with <c>FILE_RENAME_INFO.ReplaceIfExists = 0</c>.
    /// <paramref name="destination"/> is a full path, resolved independently of <c>RootDirectory</c>, so the
    /// rename can never reach a different file object than the one the caller verified through the handle.
    /// </summary>
    internal virtual bool RenameByHandle(nint handle, string destination) => throw Unsupported();

    internal virtual RawSecurityDescriptor? GetHandleSecurity(nint handle) => throw Unsupported();

    internal virtual bool SetHandleProtectedDacl(nint handle, SecurityIdentifier user) => throw Unsupported();

    internal virtual unsafe uint GetFinalPathNameByHandleW(nint handle, char* buffer, uint size, uint flags) =>
        throw Unsupported();

    internal virtual uint GetDriveTypeW(string root) => throw Unsupported();

    internal virtual unsafe bool GetVolumeInformationByHandleW(
        nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
        out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize)
    {
        serialNumber = 0;
        maxComponentLength = 0;
        fileSystemFlags = 0;
        throw Unsupported();
    }

    internal virtual unsafe bool GetVolumePathNameW(string path, char* buffer, uint size) => throw Unsupported();

    internal virtual bool CloseHandle(nint handle) => throw Unsupported();

    internal virtual nint GetConsoleWindow() => 0;

    internal virtual nint GetForegroundWindow() => 0;

    internal virtual bool TryGetExport(nint module, string name) => throw Unsupported();

    protected static NotSupportedException Unsupported() => new("Native function is not available in this function table.");

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInfo
    {
        internal uint FileAttributes;
        internal long CreationTime;
        internal long LastAccessTime;
        internal long LastWriteTime;
        internal uint VolumeSerialNumber;
        internal uint FileSizeHigh;
        internal uint FileSizeLow;
        internal uint NumberOfLinks;
        internal uint FileIndexHigh;
        internal uint FileIndexLow;

        internal long FileIndex => ((long)FileIndexHigh << 32) | FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FileIdInfo
    {
        internal ulong VolumeSerialNumber;
        internal ulong FileIdLow;
        internal ulong FileIdHigh;
    }
}
