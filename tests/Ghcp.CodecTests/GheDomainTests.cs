using System.Text.Json;
using Ghcp.Features.GitHubEnterpriseDomain;

namespace Ghcp.CodecTests;

public sealed class GheDomainTests
{
    public static IEnumerable<string> OracleRowNames()
    {
        using JsonDocument fixture = JsonDocument.Parse(
            File.ReadAllBytes(AccountRegistryEvidence.FixturePath("ghe-oracle.json")));
        return [.. fixture.RootElement.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("name").GetString()!)];
    }

    [Test, MethodDataSource(nameof(OracleRowNames)), Timeout(10_000)]
    public async Task NormalizeMatchesGheOracle(string name, CancellationToken ct)
    {
        using JsonDocument fixture = JsonDocument.Parse(
            File.ReadAllBytes(AccountRegistryEvidence.FixturePath("ghe-oracle.json")));
        JsonElement row = fixture.RootElement.GetProperty("rows").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name);
        string input = row.GetProperty("input").GetString()!;
        string? expected = row.GetProperty("expected").ValueKind == JsonValueKind.String
            ? row.GetProperty("expected").GetString()
            : null;
        string? expectedError = row.TryGetProperty("error", out JsonElement errorElement)
            ? errorElement.GetString()
            : null;
        string? delta = row.TryGetProperty("delta", out JsonElement deltaElement) ? deltaElement.GetString() : null;

        string? actual = null;
        string? actualError = null;
        try
        {
            actual = GheDomainNormalizer.Normalize(input);
        }
        catch (GheDomainException ex)
        {
            actualError = ex.Message;
        }

        await Assert.That(actual).IsEqualTo(expected).Because(name);
        await Assert.That(actualError).IsEqualTo(expectedError).Because(name);
        if (delta is not null)
        {
            await Assert.That(delta).IsEqualTo("routing-idna-ascii");
            await Assert.That(expected).IsNull().Because("the ASCII fallback rejects this hostname");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyPromotesIndividualToEnterprise(CancellationToken ct)
    {
        var target = new GheDomainTarget { AccountType = GheAccountType.Individual };

        GheDomainApplication.Apply(target, "company.ghe.com");

        await Assert.That(target.GheDomain).IsEqualTo("company.ghe.com");
        await Assert.That(target.AccountType).IsEqualTo(GheAccountType.Enterprise);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyKeepsBusinessAndEnterprise(CancellationToken ct)
    {
        var business = new GheDomainTarget { AccountType = GheAccountType.Business };
        var enterprise = new GheDomainTarget { AccountType = GheAccountType.Enterprise };

        GheDomainApplication.Apply(business, "company.ghe.com");
        GheDomainApplication.Apply(enterprise, "company.ghe.com");

        await Assert.That(business.AccountType).IsEqualTo(GheAccountType.Business);
        await Assert.That(enterprise.AccountType).IsEqualTo(GheAccountType.Enterprise);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyOverrideNormalizesAndEmptyClears(CancellationToken ct)
    {
        var normalized = new GheDomainTarget();
        GheDomainApplication.Apply(normalized, null, "Company.GHE.com");
        await Assert.That(normalized.GheDomain).IsEqualTo("company.ghe.com");
        await Assert.That(normalized.AccountType).IsEqualTo(GheAccountType.Enterprise);

        var cleared = new GheDomainTarget { AccountType = GheAccountType.Enterprise };
        GheDomainApplication.Apply(cleared, "company.ghe.com", string.Empty);
        await Assert.That(cleared.GheDomain).IsNull();
        await Assert.That(cleared.AccountType).IsEqualTo(GheAccountType.Enterprise);

        var kept = new GheDomainTarget { AccountType = GheAccountType.Individual };
        GheDomainApplication.Apply(kept, "Company.GHE.com");
        await Assert.That(kept.GheDomain).IsEqualTo("Company.GHE.com");
        await Assert.That(kept.AccountType).IsEqualTo(GheAccountType.Enterprise);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildReturnsPublicDefaults(CancellationToken ct)
    {
        GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Build(null);
        await Assert.That(urls.BaseUrl.AbsoluteUri).IsEqualTo("https://github.com/");
        await Assert.That(urls.ApiBaseUrl.AbsoluteUri).IsEqualTo("https://api.github.com/");

        GitHubEnterpriseUrls empty = GitHubEnterpriseUrls.Build(string.Empty);
        await Assert.That(empty.BaseUrl.AbsoluteUri).IsEqualTo("https://github.com/");
        await Assert.That(empty.ApiBaseUrl.AbsoluteUri).IsEqualTo("https://api.github.com/");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildReturnsCompanyDomain(CancellationToken ct)
    {
        GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Build("company.ghe.com");

        await Assert.That(urls.BaseUrl.AbsoluteUri).IsEqualTo("https://company.ghe.com/");
        await Assert.That(urls.ApiBaseUrl.AbsoluteUri).IsEqualTo("https://api.company.ghe.com/");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildNormalizesInput(CancellationToken ct)
    {
        GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Build("https://Company.GHE.com/");

        await Assert.That(urls.BaseUrl.AbsoluteUri).IsEqualTo("https://company.ghe.com/");
        await Assert.That(urls.ApiBaseUrl.AbsoluteUri).IsEqualTo("https://api.company.ghe.com/");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildRejectsInvalidWithNormalizeMessage(CancellationToken ct)
    {
        string? error = null;
        try
        {
            GitHubEnterpriseUrls.Build("github.com");
        }
        catch (GheDomainException ex)
        {
            error = ex.Message;
        }

        await Assert.That(error).IsEqualTo("GHE domain must end with .ghe.com (got \"github.com\")");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildRejectsEmptyAndMalformed(CancellationToken ct)
    {
        string? emptyError = null;
        try
        {
            GitHubEnterpriseUrls.Build("   ");
        }
        catch (GheDomainException ex)
        {
            emptyError = ex.Message;
        }

        string? malformedError = null;
        try
        {
            GitHubEnterpriseUrls.Build("bad host");
        }
        catch (GheDomainException ex)
        {
            malformedError = ex.Message;
        }

        await Assert.That(emptyError).IsEqualTo("GHE domain must not be empty");
        await Assert.That(malformedError).IsEqualTo("Invalid GHE domain: bad host");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
