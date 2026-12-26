namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The guard's own rejection: a closed function-call lane cannot be reopened. Carrying it as its own
/// type keeps the decoder's catch off any other <see cref="InvalidOperationException"/> from the
/// runtime, so no framework wording can reach the client error frame.
/// </summary>
internal sealed class ResponsesReopenException(string message) : InvalidOperationException(message);
