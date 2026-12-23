// Declarations transcribed from Microsoft's MSALRuntime*.h headers.
//
// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software
// and associated documentation files (the "Software"), to deal in the Software without restriction,
// including without limitation the rights to use, copy, modify, merge, publish, distribute,
// sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
// NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
// DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
//
// Source: pymsalruntime-0.15.0a1.tar.gz, build_resources/MSALRuntime*.h
// SHA-256: 7c130097af4364ee7fae4fe8aa7639c81886d571c1a1fafca85278529a78190d

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeNative : MsalRuntimeAbi
{
    private const string Library = "msalruntime";

    /// <summary><c>FILE_INFO_BY_HANDLE_CLASS.FileIdInfo</c>.</summary>
    private const int FileIdInfoClass = 0x12;

    /// <summary><c>FILE_INFO_BY_HANDLE_CLASS.FileRenameInfo</c>.</summary>
    private const int FileRenameInfoClass = 0x3;

    /// <summary>
    /// Offsets of <c>FILE_RENAME_INFO</c> on a 64-bit ABI: <c>ReplaceIfExists</c> (4 bytes, padded), then
    /// <c>RootDirectory</c> (a pointer), then <c>FileNameLength</c>, then the UTF-16 <c>FileName</c>.
    /// </summary>
    private const int RenameRootDirectoryOffset = 8;

    private const int RenameFileNameLengthOffset = 16;
    private const int RenameFileNameOffset = 20;

    internal static MsalRuntimeNative Instance { get; } = new();

    private MsalRuntimeNative()
    {
    }

    internal override nint Startup() => MSALRUNTIME_Startup();

    internal override void Shutdown() => MSALRUNTIME_Shutdown();

    internal override void SetIsPiiEnabled(int enabled) => MSALRUNTIME_SetIsPiiEnabled(enabled);

    internal override nint CreateAuthParameters(string clientId, string authority, out nint authParameters) =>
        MSALRUNTIME_CreateAuthParameters(clientId, authority, out authParameters);

    internal override nint SetRequestedScopes(nint authParameters, string scopes) =>
        MSALRUNTIME_SetRequestedScopes(authParameters, scopes);

    internal override nint SetRedirectUri(nint authParameters, string redirectUri) =>
        MSALRUNTIME_SetRedirectUri(authParameters, redirectUri);

    internal override nint SetAdditionalParameter(nint authParameters, string key, string value) =>
        MSALRUNTIME_SetAdditionalParameter(authParameters, key, value);

    internal override nint ReleaseAuthParameters(nint authParameters) => MSALRUNTIME_ReleaseAuthParameters(authParameters);

    internal override nint DiscoverAccountsAsync(
        string? clientId, string? correlationId, nint callback, nint callbackData, out nint asyncHandle) =>
        MSALRUNTIME_DiscoverAccountsAsync(clientId, correlationId, callback, callbackData, out asyncHandle);

    internal override nint GetDiscoverAccountsAt(nint result, int index, out nint account) =>
        MSALRUNTIME_GetDiscoverAccountsAt(result, index, out account);

    internal override nint GetDiscoverAccountsError(nint result, out nint error) =>
        MSALRUNTIME_GetDiscoverAccountsError(result, out error);

    internal override nint ReleaseDiscoverAccountsResult(nint result) =>
        MSALRUNTIME_ReleaseDiscoverAccountsResult(result);

    internal override nint SignInSilentlyAsync(
        nint authParameters, string? correlationId, nint callback, nint callbackData, out nint asyncHandle) =>
        MSALRUNTIME_SignInSilentlyAsync(authParameters, correlationId, callback, callbackData, out asyncHandle);

    internal override nint AcquireTokenSilentlyAsync(
        nint authParameters, string? correlationId, nint account, nint callback, nint callbackData, out nint asyncHandle) =>
        MSALRUNTIME_AcquireTokenSilentlyAsync(authParameters, correlationId, account, callback, callbackData, out asyncHandle);

    internal override nint SignInInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, string? accountHint, nint callback, nint callbackData,
        out nint asyncHandle) =>
        MSALRUNTIME_SignInInteractivelyAsync(parentHwnd, authParameters, correlationId, accountHint, callback, callbackData,
            out asyncHandle);

    internal override nint AcquireTokenInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, nint account, nint callback, nint callbackData,
        out nint asyncHandle) =>
        MSALRUNTIME_AcquireTokenInteractivelyAsync(parentHwnd, authParameters, correlationId, account, callback, callbackData,
            out asyncHandle);

    internal override nint ReleaseAsyncHandle(nint asyncHandle) => MSALRUNTIME_ReleaseAsyncHandle(asyncHandle);

    internal override nint CancelAsyncOperation(nint asyncHandle) => MSALRUNTIME_CancelAsyncOperation(asyncHandle);

    internal override nint GetError(nint authResult, out nint error) => MSALRUNTIME_GetError(authResult, out error);

    internal override unsafe nint GetAccessToken(nint authResult, char* accessToken, int* bufferSize) =>
        MSALRUNTIME_GetAccessToken(authResult, accessToken, bufferSize);

    internal override unsafe nint GetExpiresOn(nint authResult, long* accessTokenExpirationTime) =>
        MSALRUNTIME_GetExpiresOn(authResult, accessTokenExpirationTime);

    internal override unsafe nint GetGrantedScopes(nint authResult, char* grantedScopes, int* bufferSize) =>
        MSALRUNTIME_GetGrantedScopes(authResult, grantedScopes, bufferSize);

    internal override nint GetAccount(nint authResult, out nint account) => MSALRUNTIME_GetAccount(authResult, out account);

    internal override nint ReleaseAuthResult(nint authResult) => MSALRUNTIME_ReleaseAuthResult(authResult);

    internal override unsafe nint GetHomeAccountId(nint account, char* homeAccountId, int* bufferSize) =>
        MSALRUNTIME_GetHomeAccountId(account, homeAccountId, bufferSize);

    internal override unsafe nint GetUserName(nint account, char* userName, int* bufferSize) =>
        MSALRUNTIME_GetUserName(account, userName, bufferSize);

    internal override unsafe nint GetEnvironment(nint account, char* environment, int* bufferSize) =>
        MSALRUNTIME_GetEnvironment(account, environment, bufferSize);

    internal override nint ReleaseAccount(nint account) => MSALRUNTIME_ReleaseAccount(account);

    internal override unsafe nint GetStatus(nint error, int* responseStatus) =>
        MSALRUNTIME_GetStatus(error, responseStatus);

    internal override unsafe nint GetErrorCode(nint error, long* responseErrorCode) =>
        MSALRUNTIME_GetErrorCode(error, responseErrorCode);

    internal override unsafe nint GetTag(nint error, int* responseErrorTag) => MSALRUNTIME_GetTag(error, responseErrorTag);

    internal override unsafe nint GetContext(nint error, char* context, int* bufferSize) =>
        MSALRUNTIME_GetContext(error, context, bufferSize);

    internal override int ReleaseError(nint error) => MSALRUNTIME_ReleaseError(error);

    internal override nint LoadLibraryExW(string path, nint file, uint flags) => NativeLoadLibraryExW(path, file, flags);

    internal override bool FreeLibrary(nint module) => NativeFreeLibrary(module) != 0;

    internal override bool GetModuleHandleExW(uint flags, string name, out nint module) =>
        NativeGetModuleHandleExW(flags, name, out module) != 0;

    internal override unsafe uint GetModuleFileNameW(nint module, char* buffer, uint size) =>
        NativeGetModuleFileNameW(module, buffer, size);

    internal override nint CreateFileW(
        string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template) =>
        NativeCreateFileW(path, access, share, securityAttributes, disposition, flags, template);

    internal override bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information)
    {
        bool result = NativeGetFileInformationByHandle(handle, out NativeByHandleFileInformation native) != 0;
        information = new ByHandleFileInfo
        {
            FileAttributes = native.FileAttributes,
            CreationTime = native.CreationTime,
            LastAccessTime = native.LastAccessTime,
            LastWriteTime = native.LastWriteTime,
            VolumeSerialNumber = native.VolumeSerialNumber,
            FileSizeHigh = native.FileSizeHigh,
            FileSizeLow = native.FileSizeLow,
            NumberOfLinks = native.NumberOfLinks,
            FileIndexHigh = native.FileIndexHigh,
            FileIndexLow = native.FileIndexLow,
        };
        return result;
    }

    internal override unsafe bool GetFileIdInfo(nint handle, out FileIdInfo info)
    {
        if (NativeGetFileInformationByHandleEx(
                handle, FileIdInfoClass, out NativeFileIdInfo native, (uint)sizeof(NativeFileIdInfo)) == 0)
        {
            info = default;
            return false;
        }

        info = new FileIdInfo
        {
            VolumeSerialNumber = native.VolumeSerialNumber,
            FileIdLow = native.FileIdLow,
            FileIdHigh = native.FileIdHigh,
        };
        return true;
    }

    internal override bool SetFileDisposition(nint handle, bool delete)
    {
        if (delete)
        {
            // Try FileDispositionInfoEx (21) with FILE_DISPOSITION_DELETE (0x1) |
            // FILE_DISPOSITION_POSIX_SEMANTICS (0x2) first so Windows 10/11 unlinks the directory entry
            // immediately on handle close even if another process holds a FileShare.Delete handle
            // (never leaving finalPath delete-pending!). Fall back to legacy FileDispositionInfo (4)
            // on filesystems that do not support POSIX delete semantics.
            uint flags = 0x3u;
            unsafe
            {
                if (NativeSetFileInformationByHandleBuffer(handle, 21, (byte*)&flags, sizeof(uint)) != 0)
                {
                    return true;
                }
            }
        }

        byte value = delete ? (byte)1 : (byte)0;
        return NativeSetFileInformationByHandle(handle, 4, ref value, 1) != 0;
    }

    internal override unsafe bool RenameByHandle(nint handle, string destination)
    {
        int length = Encoding.Unicode.GetByteCount(destination);
        // Reserve 2 trailing zero bytes for the UTF-16 NUL terminator required by FILE_RENAME_INFO.FileName
        // (SetFileInformationByHandle reads FileName as a NUL-terminated PCWSTR), while FileNameLength stays
        // the exact byte length of the path without the NUL.
        byte[] buffer = new byte[RenameFileNameOffset + length + sizeof(char)];
        fixed (byte* start = buffer)
        {
            *(uint*)start = 0;
            *(nint*)(start + RenameRootDirectoryOffset) = 0;
            *(uint*)(start + RenameFileNameLengthOffset) = (uint)length;
            Encoding.Unicode.GetBytes(destination, new Span<byte>(start + RenameFileNameOffset, length));
            return NativeSetFileInformationByHandleBuffer(
                handle, FileRenameInfoClass, start, (uint)buffer.Length) != 0;
        }
    }

    internal override RawSecurityDescriptor? GetHandleSecurity(nint handle) =>
        MsalRuntimePathSecurity.ReadHandleDescriptor(handle);

    internal override bool SetHandleProtectedDacl(nint handle, SecurityIdentifier user) =>
        MsalRuntimePathSecurity.ApplyHandleProtectedDacl(handle, user);

    internal override unsafe uint GetFinalPathNameByHandleW(nint handle, char* buffer, uint size, uint flags) =>
        NativeGetFinalPathNameByHandleW(handle, buffer, size, flags);

    internal override uint GetDriveTypeW(string root) => NativeGetDriveTypeW(root);

    internal override unsafe bool GetVolumeInformationByHandleW(
        nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
        out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize) =>
        NativeGetVolumeInformationByHandleW(handle, volumeName, volumeNameSize, out serialNumber, out maxComponentLength,
            out fileSystemFlags, fileSystemName, fileSystemNameSize) != 0;

    internal override unsafe bool GetVolumePathNameW(string path, char* buffer, uint size) =>
        NativeGetVolumePathNameW(path, buffer, size) != 0;

    internal override bool CloseHandle(nint handle) => NativeCloseHandle(handle) != 0;

    internal override nint GetConsoleWindow() => NativeGetConsoleWindow();

    internal override nint GetForegroundWindow() => NativeGetForegroundWindow();

    internal override bool TryGetExport(nint module, string name) => NativeLibrary.TryGetExport(module, name, out _);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_Startup")]
    private static partial nint MSALRUNTIME_Startup();

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_Shutdown")]
    private static partial void MSALRUNTIME_Shutdown();

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SetIsPiiEnabled")]
    private static partial void MSALRUNTIME_SetIsPiiEnabled(int enabled);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_CreateAuthParameters", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_CreateAuthParameters(string clientId, string authority, out nint authParameters);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SetRequestedScopes", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_SetRequestedScopes(nint authParameters, string scopes);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SetRedirectUri", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_SetRedirectUri(nint authParameters, string redirectUri);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SetAdditionalParameter", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_SetAdditionalParameter(nint authParameters, string key, string value);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseAuthParameters")]
    private static partial nint MSALRUNTIME_ReleaseAuthParameters(nint authParameters);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_DiscoverAccountsAsync", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_DiscoverAccountsAsync(
        string? clientId, string? correlationId, nint callback, nint callbackData, out nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetDiscoverAccountsAt")]
    private static partial nint MSALRUNTIME_GetDiscoverAccountsAt(nint result, int index, out nint account);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetDiscoverAccountsError")]
    private static partial nint MSALRUNTIME_GetDiscoverAccountsError(nint result, out nint error);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseDiscoverAccountsResult")]
    private static partial nint MSALRUNTIME_ReleaseDiscoverAccountsResult(nint result);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SignInSilentlyAsync", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_SignInSilentlyAsync(
        nint authParameters, string? correlationId, nint callback, nint callbackData, out nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_AcquireTokenSilentlyAsync", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_AcquireTokenSilentlyAsync(
        nint authParameters, string? correlationId, nint account, nint callback, nint callbackData, out nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_SignInInteractivelyAsync", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_SignInInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, string? accountHint, nint callback, nint callbackData,
        out nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_AcquireTokenInteractivelyAsync", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint MSALRUNTIME_AcquireTokenInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, nint account, nint callback, nint callbackData,
        out nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseAsyncHandle")]
    private static partial nint MSALRUNTIME_ReleaseAsyncHandle(nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_CancelAsyncOperation")]
    private static partial nint MSALRUNTIME_CancelAsyncOperation(nint asyncHandle);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetError")]
    private static partial nint MSALRUNTIME_GetError(nint authResult, out nint error);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetAccessToken")]
    private static unsafe partial nint MSALRUNTIME_GetAccessToken(nint authResult, char* accessToken, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetExpiresOn")]
    private static unsafe partial nint MSALRUNTIME_GetExpiresOn(nint authResult, long* accessTokenExpirationTime);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetGrantedScopes")]
    private static unsafe partial nint MSALRUNTIME_GetGrantedScopes(nint authResult, char* grantedScopes, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetAccount")]
    private static partial nint MSALRUNTIME_GetAccount(nint authResult, out nint account);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseAuthResult")]
    private static partial nint MSALRUNTIME_ReleaseAuthResult(nint authResult);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetHomeAccountId")]
    private static unsafe partial nint MSALRUNTIME_GetHomeAccountId(nint account, char* homeAccountId, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetUserName")]
    private static unsafe partial nint MSALRUNTIME_GetUserName(nint account, char* userName, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetEnvironment")]
    private static unsafe partial nint MSALRUNTIME_GetEnvironment(nint account, char* environment, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseAccount")]
    private static partial nint MSALRUNTIME_ReleaseAccount(nint account);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetStatus")]
    private static unsafe partial nint MSALRUNTIME_GetStatus(nint error, int* responseStatus);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetErrorCode")]
    private static unsafe partial nint MSALRUNTIME_GetErrorCode(nint error, long* responseErrorCode);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetTag")]
    private static unsafe partial nint MSALRUNTIME_GetTag(nint error, int* responseErrorTag);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_GetContext")]
    private static unsafe partial nint MSALRUNTIME_GetContext(nint error, char* context, int* bufferSize);

    [LibraryImport(Library, EntryPoint = "MSALRUNTIME_ReleaseError")]
    private static partial int MSALRUNTIME_ReleaseError(nint error);

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint NativeLoadLibraryExW(string path, nint file, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FreeLibrary", SetLastError = true)]
    private static partial int NativeFreeLibrary(nint module);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NativeGetModuleHandleExW(uint flags, string name, out nint module);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint NativeGetModuleFileNameW(nint module, char* buffer, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint NativeCreateFileW(
        string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    private static partial int NativeGetFileInformationByHandle(nint handle, out NativeByHandleFileInformation information);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static partial int NativeGetFileInformationByHandleEx(
        nint handle, int fileInformationClass, out NativeFileIdInfo info, uint bufferSize);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static partial int NativeSetFileInformationByHandle(
        nint handle, int fileInformationClass, ref byte info, uint bufferSize);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static unsafe partial int NativeSetFileInformationByHandleBuffer(
        nint handle, int fileInformationClass, byte* info, uint bufferSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint NativeGetFinalPathNameByHandleW(nint handle, char* buffer, uint size, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint NativeGetDriveTypeW(string root);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    private static unsafe partial int NativeGetVolumeInformationByHandleW(
        nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
        out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int NativeGetVolumePathNameW(string path, char* buffer, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    private static partial int NativeCloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetConsoleWindow")]
    private static partial nint NativeGetConsoleWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static partial nint NativeGetForegroundWindow();

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct NativeByHandleFileInformation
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
    }

    /// <summary><c>FILE_ID_INFO</c>: a 64-bit volume serial number and the 128-bit file id (ReFS-safe).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NativeFileIdInfo
    {
        internal ulong VolumeSerialNumber;
        internal ulong FileIdLow;
        internal ulong FileIdHigh;
    }
}
