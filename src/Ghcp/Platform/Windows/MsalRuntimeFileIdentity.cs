namespace Ghcp.Platform.Windows;

/// <summary>
/// File identity as the loader compares it. <c>FILE_ID_INFO</c> (a 64-bit volume serial number plus the
/// 128-bit file id) is preferred and compared losslessly, so ReFS identities are never truncated; the
/// legacy <c>BY_HANDLE_FILE_INFORMATION</c> 64-bit index is only a fallback for a file system that
/// rejects <c>FileIdInfo</c>, such as FAT32.
/// </summary>
internal readonly struct MsalRuntimeFileIdentity(
    ulong volumeSerialNumber, ulong fileIdLow, ulong fileIdHigh, bool wide)
{
    internal ulong VolumeSerialNumber { get; } = volumeSerialNumber;

    internal ulong FileIdLow { get; } = fileIdLow;

    internal ulong FileIdHigh { get; } = fileIdHigh;

    /// <summary>Whether the identity carries the full 128-bit file id instead of the legacy index.</summary>
    internal bool Wide { get; } = wide;

    internal static MsalRuntimeFileIdentity Capture(
        MsalRuntimeAbi abi, nint handle, MsalRuntimeAbi.ByHandleFileInfo information) =>
        abi.GetFileIdInfo(handle, out MsalRuntimeAbi.FileIdInfo info)
            ? new MsalRuntimeFileIdentity(
                info.VolumeSerialNumber, info.FileIdLow, info.FileIdHigh, wide: true)
            : new MsalRuntimeFileIdentity(
                information.VolumeSerialNumber, (ulong)information.FileIndex, 0, wide: false);

    internal bool Matches(MsalRuntimeFileIdentity other) =>
        VolumeSerialNumber == other.VolumeSerialNumber
        && FileIdLow == other.FileIdLow
        && (!Wide || !other.Wide || FileIdHigh == other.FileIdHigh);
}
