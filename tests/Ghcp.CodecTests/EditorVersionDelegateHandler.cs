namespace Ghcp.CodecTests;

/// <summary>A scripted handler: records calls and replies with the test's own task.</summary>
public sealed class EditorVersionDelegateHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
    private int _calls;

    public EditorVersionDelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public int Calls => Volatile.Read(ref _calls);

    public List<string> RequestUris { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        lock (RequestUris)
        {
            RequestUris.Add(request.RequestUri!.AbsoluteUri);
        }

        return _handler(request, cancellationToken);
    }
}
