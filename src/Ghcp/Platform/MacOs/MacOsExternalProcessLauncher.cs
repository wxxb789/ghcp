using System.Diagnostics;

namespace Ghcp.Platform.MacOs;

public sealed class MacOsExternalProcessLauncher : IExternalProcessLauncher
{
    public static ProcessStartInfo BuildOpenUrlStartInfo(Uri url)
    {
        OpenUrlValidation.Validate(url);
        var startInfo = new ProcessStartInfo("open")
        {
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(url.AbsoluteUri);
        return startInfo;
    }

    public void OpenUrl(Uri url)
    {
        ProcessStartInfo startInfo = BuildOpenUrlStartInfo(url);
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to start open.");
        }
    }
}
