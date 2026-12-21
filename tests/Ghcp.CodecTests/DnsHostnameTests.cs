using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class DnsHostnameTests
{
    [Test, Timeout(10_000)]
    public async Task DigitsOnlyMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameDigitsOnly, DnsHostname.IsDigitsOnly, ct);

    [Test, Timeout(10_000)]
    public async Task HexNumberMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameHexNumber, DnsHostname.IsHexNumber, ct);

    [Test, Timeout(10_000)]
    public async Task LabelMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameLabel, DnsHostname.IsValidLabel, ct);
}
