namespace Ghcp.Features.GitHubDeviceFlow;

public sealed record DeviceCodeGrant(
    string DeviceCode,
    string UserCode,
    Uri VerificationUri,
    int ExpiresInSeconds,
    int IntervalSeconds)
{
    public override string ToString() =>
        $"DeviceCodeGrant(userCode={UserCode}, expiresIn={ExpiresInSeconds}s, interval={IntervalSeconds}s)";
}
