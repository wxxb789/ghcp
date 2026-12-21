using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class AccountRoutingNameTests
{
    [Test]
    public async Task PatternMatchesRegexOracle() =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.AccountRoutingNamePattern, AccountRoutingName.IsValidName);

    [Test]
    [Arguments(" Work ", "Work", true)]
    [Arguments("a.b-c_d", "a.b-c_d", true)]
    [Arguments("a\n", "a", true)]
    [Arguments("-bad", "", false)]
    [Arguments("café", "", false)]
    public async Task TryNormalizeTrimsAndValidates(string raw, string expectedNormalized, bool expected)
    {
        bool ok = AccountRoutingName.TryNormalize(raw, out string normalized, out string? error);

        await Assert.That(ok).IsEqualTo(expected);
        if (expected)
        {
            await Assert.That(normalized).IsEqualTo(expectedNormalized);
            await Assert.That(error).IsNull();
        }
        else
        {
            await Assert.That(error).IsNotNull();
        }
    }
}
