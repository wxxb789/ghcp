namespace Ghcp.HostTests;

internal static class WindowsTestDirectory
{
    internal static string New()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData))
        {
            throw new InvalidOperationException("Windows test app root requires %LOCALAPPDATA%.");
        }

        string root = Path.Combine(localAppData, "ghcp-tests");
        string temp = Path.GetFullPath(Path.GetTempPath());
        if (Path.GetFullPath(root).StartsWith(temp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Windows test app root must not be under Path.GetTempPath(): " + root);
        }

        Directory.CreateDirectory(root);
        DateTime cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (string stale in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(stale) < cutoff)
                {
                    Directory.Delete(stale, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        string directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
