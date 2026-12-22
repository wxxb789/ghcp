using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class AccountRoutingNameTests
{
    [Test, Timeout(10_000)]
    public async Task PatternMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.AccountRoutingNamePattern, AccountRoutingName.IsValidName, ct);

    [Test, Timeout(10_000)]
    [Arguments(" Work ", "Work", true)]
    [Arguments("a.b-c_d", "a.b-c_d", true)]
    [Arguments("a\n", "a", true)]
    [Arguments("-bad", "", false)]
    [Arguments("café", "", false)]
    public async Task TryNormalizeTrimsAndValidates(string raw, string expectedNormalized, bool expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
