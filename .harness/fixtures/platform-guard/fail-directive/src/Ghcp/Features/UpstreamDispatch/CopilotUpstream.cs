namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotUpstream
{
#if WINDOWS
    public static string Transport => "named-pipe";
#else
    public static string Transport => "tcp";
#endif
}
