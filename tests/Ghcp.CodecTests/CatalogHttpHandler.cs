using System.Net;

namespace Ghcp.CodecTests;

public sealed class CatalogHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
    private int _calls;
    private int _active;
    private int _maxActive;

    public CatalogHttpHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public int Calls => Volatile.Read(ref _calls);

    public int MaxActive => Volatile.Read(ref _maxActive);

    public List<string?> ApiVersions { get; } = [];

    public List<string?> Authorizations { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        int call = Interlocked.Increment(ref _calls);
        int active = Interlocked.Increment(ref _active);
        int observed = Volatile.Read(ref _maxActive);
        while (active > observed)
        {
            int previous = Interlocked.CompareExchange(ref _maxActive, active, observed);
            if (previous == observed)
            {
                break;
            }

            observed = previous;
        }

        ApiVersions.Add(request.Headers.TryGetValues("x-github-api-version", out IEnumerable<string>? versions)
            ? versions.FirstOrDefault()
            : null);
        Authorizations.Add(request.Headers.Authorization?.ToString());

        for (int i = 0; i < 3; i++)
        {
            await Task.Yield();
        }

        Interlocked.Decrement(ref _active);
        return _respond(request, call);
    }
}
