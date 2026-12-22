using Ghcp.Features.GitHubTokenStore;

namespace Ghcp.CodecTests;

public sealed class GitHubTokenCodecTests
{
    [Test]
    [Arguments("ghu_FAKE_0001", "Z2h1X0ZBS0VfMDAwMQ==")]
    [Arguments("ghu_FAKE~~??0001", "Z2h1X0ZBS0V+fj8/MDAwMQ==")]
    [Arguments("ghu_FAKE_0001\u0085", "Z2h1X0ZBS0VfMDAwMcKF")]
    public async Task CanonicalTokensRoundTrip(string plainToken, string expectedBase64)
    {
        string encoded = GitHubTokenCodec.EncodeCanonical(plainToken);
        await Assert.That(encoded).IsEqualTo(expectedBase64);

        bool ok = GitHubTokenCodec.TryDecodeCanonical(encoded, out string decoded);
        await Assert.That(ok).IsTrue();
        await Assert.That(decoded).IsEqualTo(plainToken);
    }

    [Test]
    public async Task EncodeCanonicalTrimsEcmaScriptWhitespaceIncludingBomButNotNel()
    {
        await Assert.That(GitHubTokenCodec.EncodeCanonical("\uFEFFghu_FAKE_0001\uFEFF"))
            .IsEqualTo("Z2h1X0ZBS0VfMDAwMQ==");
        await Assert.That(GitHubTokenCodec.EncodeCanonical("ghu_FAKE_0001\u0085"))
            .IsEqualTo("Z2h1X0ZBS0VfMDAwMcKF");
    }

    [Test]
    [Arguments("", "empty")]
    [Arguments("Z2h1X0ZBS0VfMDAwMQ", "missing padding")]
    [Arguments("Z2h1X0ZBS0VfMDAwMR==", "extra/non-canonical padding bits")]
    [Arguments("Z2h1X0ZBS0V-fj8_MDAwMQ==", "base64url alphabet")]
    [Arguments(" Z2h1X0ZBS0VfMDAwMQ==", "leading whitespace")]
    [Arguments("Z2h1X0ZBS0VfMDAwMQ==\n", "trailing whitespace")]
    [Arguments("IGdodV9GQUtFXzAwMDEg", "decoded token has surrounding whitespace")]
    [Arguments("77u/Z2h1X0ZBS0VfMDAwMQ==", "decoded token has leading U+FEFF BOM (trimmed by JS String.prototype.trim)")]
    [Arguments("/w==", "invalid UTF-8")]
    public async Task NonCanonicalOrInvalidInputsAreRejected(string candidate, string reason)
    {
        bool ok = GitHubTokenCodec.TryDecodeCanonical(candidate, out string decoded);
        await Assert.That(ok).IsFalse().Because(reason);
        await Assert.That(decoded).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("default", true)]
    [Arguments("work_1.dev-2", true)]
    [Arguments("m365", false)]
    [Arguments("-bad", false)]
    [Arguments("bad name", false)]
    [Arguments("", false)]
    public async Task AccountNameValidationMatchesContract(string raw, bool expected)
    {
        bool ok = GitHubAccountName.TryNormalize(raw, out string normalized, out string? error);
        await Assert.That(ok).IsEqualTo(expected);

        if (expected)
        {
            await Assert.That(normalized).IsEqualTo(raw.Trim());
            await Assert.That(error).IsNull();
        }
        else
        {
            await Assert.That(error).IsNotNull();
        }
    }

    [Test, Timeout(10_000)]
    public async Task AccountNamePatternMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(RegexOracle.GitHubAccountNamePattern, GitHubAccountName.IsValidName, ct);

    [Test, Timeout(10_000)]
    public async Task Base64PatternAndDecoderMatchRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyBase64Async(
            GitHubTokenCodec.IsCanonicalBase64,
            input => GitHubTokenCodec.TryDecodeCanonical(input, out string token) ? token : null,
            ct);
}
