namespace Ghcp.Kernel.UpstreamCredentials;

public interface IUpstreamBearerSource
{
    ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken);

    ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken);
}
