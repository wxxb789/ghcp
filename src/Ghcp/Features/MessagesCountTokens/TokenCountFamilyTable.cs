namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// The count route's calibration tables, keyed by the family of the **requested** model
/// (`count-tokens-handler.ts:11-27,87-107`). The factor and the tool overhead are properties of the
/// client's model id; the encoding and the tool constants come from the resolved catalog row.
/// </summary>
public static class TokenCountFamilyTable
{
    /// <summary>`bin/ghc-proxy` `inferModelFamily`: prefix test on the model id, `other` otherwise.</summary>
    public static TokenCountFamily Infer(string model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.StartsWith("claude", StringComparison.Ordinal))
        {
            return TokenCountFamily.Claude;
        }

        if (model.StartsWith("gpt", StringComparison.Ordinal)
            || model.StartsWith("o1", StringComparison.Ordinal)
            || model.StartsWith("o3", StringComparison.Ordinal)
            || model.StartsWith("o4", StringComparison.Ordinal))
        {
            return TokenCountFamily.Gpt;
        }

        return model.StartsWith("grok", StringComparison.Ordinal) ? TokenCountFamily.Grok : TokenCountFamily.Other;
    }

    /// <summary>`ESTIMATION_FACTOR`: `other` has no entry, so the product of an integer total is unchanged.</summary>
    public static double Factor(TokenCountFamily family) => family switch
    {
        TokenCountFamily.Claude => 1.15,
        TokenCountFamily.Grok => 1.03,
        TokenCountFamily.Gpt => 1.10,
        _ => 1d,
    };

    /// <summary>`TOOL_OVERHEAD_TOKENS`: `other` has no entry, so it adds nothing.</summary>
    public static int ToolOverhead(TokenCountFamily family) => family switch
    {
        TokenCountFamily.Claude or TokenCountFamily.Gpt => 346,
        TokenCountFamily.Grok => 480,
        _ => 0,
    };
}
