namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>The structural state of one tool-call lane's arguments stream (ghc-proxy `WhitespaceRunState`).</summary>
public readonly record struct RunState(int ConsecutiveWhitespaceCount, bool InString, bool Escaped);
