using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class DnsHostnameTests
{
    [Test]
    public async Task DigitsOnlyMatchesRegexOracle() =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameDigitsOnly, DnsHostname.IsDigitsOnly);

    [Test]
    public async Task HexNumberMatchesRegexOracle() =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameHexNumber, DnsHostname.IsHexNumber);

    [Test]
    public async Task LabelMatchesRegexOracle() =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.DnsHostnameLabel, DnsHostname.IsValidLabel);
}
