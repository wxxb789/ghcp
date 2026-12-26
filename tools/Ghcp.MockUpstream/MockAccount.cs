namespace Ghcp.MockUpstream;

/// <summary>
/// One routed GitHub account served by the mock: its GitHub token exchanges to its own Copilot
/// bearer, its own catalog and its own scripted responses/hold gates.
/// </summary>
public sealed record MockAccount
{
    public required string Name { get; init; }

    public required string GitHubToken { get; init; }

    public required string CopilotToken { get; init; }

    public string? ModelsBody { get; init; }

    /// <summary>Per-path script steps for this account, keyed like the control endpoint scripts.</summary>
    public IReadOnlyDictionary<string, MockScriptStep[]>? Script { get; init; }
}
