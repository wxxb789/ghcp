using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class IntegerArgumentsTests
{
    [Test]
    public async Task DigitsOnlyMatchesRegexOracle() =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.IntegerArgumentsDigitsOnly, IntegerArguments.IsDigitsOnly);

    [Test]
    [Arguments(" 8080 ", 8080, true)]
    [Arguments("1\n", 1, true)]
    [Arguments("1", 1, true)]
    [Arguments("+80", 0, false)]
    [Arguments("0x50", 0, false)]
    [Arguments("0", 0, false)]
    [Arguments("65536", 0, false)]
    public async Task TryParseTrimsThenEnforcesRange(string raw, int expected, bool ok)
    {
        bool actual = IntegerArguments.TryParse(raw, 1, 65535, out int value);

        await Assert.That(actual).IsEqualTo(ok);
        await Assert.That(value).IsEqualTo(ok ? expected : 0);
    }
}
