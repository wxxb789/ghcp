namespace Ghcp.Kernel.Wire;

/// <summary>One configured Responses parameter-filter rule: model globs and the params they strip.</summary>
public sealed record ResponseParameterFilterRule(IReadOnlyList<string> Models, IReadOnlyList<string> Params);
