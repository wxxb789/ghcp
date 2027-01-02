namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>One property name, or one array index when <paramref name="Name"/> is null.</summary>
internal readonly record struct ResponsesPathSegment(string? Name, int Index);
