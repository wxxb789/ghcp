using System.Diagnostics;

namespace Ghcp.Platform.Windows;

public sealed class WindowsExternalProcessLauncher : IExternalProcessLauncher
{
    public static ProcessStartInfo BuildOpenUrlStartInfo(Uri url)
    {
        OpenUrlValidation.Validate(url);
        return new ProcessStartInfo(url.AbsoluteUri)
        {
            UseShellExecute = true,
        };
    }

    public void OpenUrl(Uri url)
    {
        ProcessStartInfo startInfo = BuildOpenUrlStartInfo(url);
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to launch browser for URL.");
        }
    }
}
