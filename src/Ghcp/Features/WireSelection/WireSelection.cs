using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.WireSelection;

public readonly record struct WireSelection(PassthroughDecision Decision, ProxyError? Rejection = null);
