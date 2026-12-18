namespace Ghcp.Kernel.UpstreamCredentials;

/// <summary>The Copilot token has not been acquired yet; distinct from any other InvalidOperationException.</summary>
public sealed class CopilotBearerUnavailableException : Exception
{
    public CopilotBearerUnavailableException(string message)
        : base(message)
    {
    }
}
