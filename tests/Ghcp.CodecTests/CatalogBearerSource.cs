using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.CodecTests;

public sealed class CatalogBearerSource : IUpstreamBearerSource
{
    private string _token = "initial-token";
    private int _refreshes;

    public int Refreshes => _refreshes;

    public string? CurrentToken => _token;

    public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(Bearer());

    public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _refreshes, 1) == 0)
        {
            _token = "refreshed-token";
        }

        return ValueTask.FromResult<UpstreamBearer?>(Bearer());
    }

    private UpstreamBearer Bearer() =>
        new(new Uri("https://copilot.api.test/"), _token, DateTimeOffset.UtcNow.AddHours(1));
}
