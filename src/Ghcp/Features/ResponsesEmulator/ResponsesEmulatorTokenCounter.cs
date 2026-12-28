using System.Text.Json.Nodes;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>Local emulator <c>input_tokens</c> estimation over the effective input items array.</summary>
internal static class ResponsesEmulatorTokenCounter
{
    private static readonly TokenizerBackend O200kBackend = new(TokenizerEncoding.O200kBase);
    private static readonly TokenizerBackend Cl100kBackend = new(TokenizerEncoding.Cl100kBase);

    internal static int Count(JsonArray effectiveInputItems, string? tokenizerName)
    {
        byte[] serialized = ResponsesEmulatorJson.Serialize(effectiveInputItems);
        string canonical = JsJsonWriter.Stringify(serialized);
        (TokenizerEncoding encoding, _) = TokenCounter.SelectEncoding(tokenizerName);
        TokenizerBackend backend = encoding == TokenizerEncoding.Cl100kBase ? Cl100kBackend : O200kBackend;
        return backend.Count(canonical);
    }
}
