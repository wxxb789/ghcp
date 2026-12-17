namespace Ghcp.Kernel.UpstreamCredentials;

public interface IUpstreamBearerSource
{
    /// <summary>The token currently held, or null before the first exchange. Never triggers a refresh.</summary>
    string? CurrentToken { get; }

    ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken);

    ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken);
}
