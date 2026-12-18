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

    public Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("the browser test double never runs a child process");
}
