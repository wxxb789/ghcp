namespace Ghcp.Features.StartCommand;

public sealed record ResolvedStartOrigin(
    GitHubTokenOriginKind Kind,
    string GitHubToken)
{
    public override string ToString() => $"ResolvedStartOrigin({Kind})";
}
