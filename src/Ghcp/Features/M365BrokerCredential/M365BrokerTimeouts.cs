namespace Ghcp.Features.M365BrokerCredential;

public sealed record M365BrokerTimeouts(TimeSpan Call, TimeSpan SignIn, TimeSpan Pass, TimeSpan Unhealthy)
{
    public static M365BrokerTimeouts Default { get; } =
        new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(60));
}
