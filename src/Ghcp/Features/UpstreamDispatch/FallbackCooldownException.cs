namespace Ghcp.Features.UpstreamDispatch;

// Admission rejected the fallback before this send (including a send after a 401 refresh).
internal sealed class FallbackCooldownException() : Exception("The fallback upstream is in cooldown.");
