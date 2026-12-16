using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class TestBrowserLauncher : IExternalProcessLauncher
{
    public List<Uri> OpenedUrls { get; } = [];

    public Exception? ThrowOnOpen { get; init; }

    public void OpenUrl(Uri url)
    {
        OpenUrlValidation.Validate(url);
        OpenedUrls.Add(url);
        if (ThrowOnOpen is not null)
        {
            throw ThrowOnOpen;
        }
    }
}
