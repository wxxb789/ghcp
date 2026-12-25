namespace Ghcp.Features.MessagesCountTokens;

/// <summary>ghc-proxy's `CapiProfile['family']` as `inferModelFamily` computes it (`core/capi/profile.ts:43-54`).</summary>
public enum TokenCountFamily
{
    Other,
    Claude,
    Gpt,
    Grok,
}
