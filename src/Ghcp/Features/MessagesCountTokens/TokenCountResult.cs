namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// One count, with the split ghc-proxy's `getTokenCount` returns and the calibration applied after it.
/// <see cref="RequestedEncoding"/> and <see cref="Encoding"/> are recorded because the `tokenizer` delta has
/// no client-visible carrier: a legacy encoding is counted with o200k and differs by construction.
/// </summary>
public sealed record TokenCountResult(
    long InputTokens,
    long OutputTokens,
    long CalibratedTokens,
    TokenizerEncoding Encoding,
    TokenizerEncoding? RequestedEncoding,
    TokenCountFamily Family,
    string[] Effects)
{
    /// <summary>The `{"input_tokens":N}` number the route answers.</summary>
    public long TotalTokens { get; init; }
}
