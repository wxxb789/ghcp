namespace Ghcp.Kernel.ProxyErrors;

/// <summary>
/// A terminal upstream failure at the exact shaped request body the dispatcher sent. The body is the
/// dispatch attempt body (<c>UpstreamAttempt.Body</c>), never the raw client request, so a failed-payload
/// dump records what Copilot received (reference <c>ctx.payload</c> after ingest and transform).
/// </summary>
public sealed record UpstreamFailedPayload(int Status, ReadOnlyMemory<byte> UpstreamBody, string DefaultError);
