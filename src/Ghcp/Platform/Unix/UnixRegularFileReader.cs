using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ghcp.Platform.Unix;

internal static partial class UnixRegularFileReader
{
    private const int FileTypeMask = 0xF000;
    private const int RegularFile = 0x8000;
    private static readonly int OpenFlags = OperatingSystem.IsMacOS()
        ? 0x01000004 // O_CLOEXEC | O_NONBLOCK on Darwin.
        : 0x00080800; // O_CLOEXEC | O_NONBLOCK on Linux.

    public static FileStream Open(string path)
    {
        // Validate the path before opening a special file. Nonblocking open and a second check
        // on the descriptor also cover a FIFO swapped into the path after the first check.
        path = Path.GetFullPath(path);
        if (Stat(path, out FileStatus before) != 0 || (before.Mode & FileTypeMask) != RegularFile)
        {
            throw new IOException("Not a readable regular file.");
        }

        var handle = new SafeFileHandle((nint)OpenReadOnly(path, OpenFlags), ownsHandle: true);
        try
        {
            if (handle.IsInvalid || FStat(handle, out FileStatus after) != 0
                || (after.Mode & FileTypeMask) != RegularFile)
            {
                throw new IOException("Not a readable regular file.");
            }

            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenReadOnly(string path, int flags);

    // No public BCL API exposes the st_mode file-type bits: FileAttributes collapses FIFOs to
    // Normal and File.GetUnixFileMode returns permission bits only. The PAL normalizes the
    // different Linux and Darwin stat layouts; RegularFileReaderTests pins the layout on every RID.
    [LibraryImport("System.Native", EntryPoint = "SystemNative_Stat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, out FileStatus status);

    [LibraryImport("System.Native", EntryPoint = "SystemNative_FStat")]
    private static partial int FStat(SafeFileHandle descriptor, out FileStatus status);

    // Only Mode at offset 4 is read; the size is deliberately oversized for the private runtime layout.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStatus
    {
        [FieldOffset(4)]
        public int Mode;
    }
}
