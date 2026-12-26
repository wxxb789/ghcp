using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;

namespace Ghcp.Features.RequestGuard;

public sealed class RequestGuardChain(RequestRateLimiter? rateLimiter, ManualApprovalGate? approval) : IRequestGuard
{
    internal RequestRateLimiter? RateLimiter => rateLimiter;

    internal ManualApprovalGate? ApprovalGate => approval;

    public async ValueTask AcquireAsync(ErrorDialectKind dialect, CancellationToken cancellationToken)
    {
        if (rateLimiter is not null)
        {
            await rateLimiter.AcquireAsync(cancellationToken);
        }

        if (approval is not null)
        {
            await approval.AcquireAsync(cancellationToken);
        }
    }
}
