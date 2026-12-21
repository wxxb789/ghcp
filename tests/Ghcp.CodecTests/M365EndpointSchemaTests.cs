using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class M365EndpointSchemaTests
{
    [Test]
    public async Task TrailingSlashesMatchesRegexOracle() =>
        await RegexOracle.VerifyReplacementAsync(
            RegexOracle.M365EndpointSchemaTrailingSlashes,
            M365EndpointSchema.RemoveTrailingSlashes);

    [Test]
    [Arguments("https://delve.office.com/api/v1/llmapi///", "https://delve.office.com/api/v1/llmapi")]
    [Arguments("https://office.com/a//", "https://office.com/a")]
    public async Task ParseRemovesTrailingSlashes(string input, string expected)
    {
        using JsonDocument document = JsonDocument.Parse("\"" + input + "\"");
        Uri parsed = M365EndpointSchema.Parse(document.RootElement);

        await Assert.That(parsed.AbsoluteUri).IsEqualTo(expected);
    }
}
