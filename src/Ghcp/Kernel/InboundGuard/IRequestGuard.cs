using Ghcp.Kernel.ErrorDialect;

namespace Ghcp.Kernel.InboundGuard;

public interface IRequestGuard
{
    ValueTask AcquireAsync(ErrorDialectKind dialect, CancellationToken cancellationToken);
}
