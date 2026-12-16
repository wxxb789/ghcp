namespace Ghcp.Features.GhcpConfiguration;

public sealed record ResponsesApiParameterFilter(IReadOnlyList<string> Models, IReadOnlyList<string> Params);
