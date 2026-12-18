using System.Text;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// Writes an executable script atomically. The atomic rename does not prevent ETXTBSY: the temporary and
/// final paths are the same inode, and another test in the same process that starts a child while the
/// write fd is open can pass an inherited copy to that child until its exec (O_CLOEXEC closes it only at
/// exec). The fix that works is <c>[NotInParallel("exec-script")]</c>: any CodecTests class that starts
/// a real child process must join the "exec-script" key.
/// </summary>
internal static class ExecutableScript
{
    public static void Write(string path, string content)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new ArgumentException($"'{path}' has no directory", nameof(path));
        string temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            File.Move(temporary, path, overwrite: false);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
