using System.Runtime.InteropServices;

namespace Ghcp.CodecTests.Platform;

internal static partial class BundleFifo
{
    public static string CreateSpecialPath(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return @"\\.\NUL";
        }

        string path = Path.Combine(directory, "ca.fifo");
        if (MakeFifo(path, 0x180) != 0)
        {
            throw new IOException("Could not create the FIFO fixture.");
        }

        return path;
    }

    [LibraryImport("libc", EntryPoint = "mkfifo", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeFifo(string path, uint mode);
}
