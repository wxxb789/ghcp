using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

internal sealed record CrossWireRequestRun(
    byte[]? Body,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> Effects,
    ProxyError? Error,
    OpenAiResponsesBridgeContext? BridgeContext = null);
