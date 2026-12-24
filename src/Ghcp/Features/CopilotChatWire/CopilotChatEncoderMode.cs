namespace Ghcp.Features.CopilotChatWire;

/// <summary>
/// Which Chat request payload a caller wants. `CountTokens` suppresses the shaper's transport writes
/// (`stream_options`, `copilot_cache_control`), the fields ghc-proxy's `stripTransportFields`
/// (`plan-builder.ts:287-296`) removes before counting; every generation field is written as in `Normal`.
/// </summary>
public enum CopilotChatEncoderMode
{
    Normal,
    CountTokens,
}
