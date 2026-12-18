using System.Globalization;
using System.Text;
using Ghcp.Features.CheckUsageCommand;
using Ghcp.Features.UsageStatus;

namespace Ghcp.CodecTests;

public sealed class CheckUsageReportTests
{
    private const string FullUsage =
        """
        {"copilot_plan":"individual","quota_reset_date":"2026-02-01","quota_snapshots":{"premium_interactions":{"entitlement":300,"remaining":297,"percent_remaining":99},"chat":{"entitlement":0,"remaining":0,"percent_remaining":100},"completions":{"entitlement":1000,"remaining":250,"percent_remaining":25}}}
        """;

    [Test]
    public async Task TheFullFixturePrintsGhcpProxysLinesInOrder()
    {
        await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(FullUsage), out CopilotUsage? usage)).IsTrue();

        var output = new StringWriter();
        CheckUsageReport.Write(usage!, output);

        await Assert.That(output.ToString()).IsEqualTo(
            "Copilot Usage (plan: individual)\n"
            + "Quota resets: 2026-02-01\n"
            + "\n"
            + "Quotas:\n"
            + "  Premium: 3/300 used (1.0% used, 99.0% remaining)\n"
            + "  Chat: 0/0 used (0.0% used, 100.0% remaining)\n"
            + "  Completions: 750/1000 used (75.0% used, 25.0% remaining)\n");
    }

    [Test]
    public async Task AnAbsentSnapshotPrintsNotAvailable()
    {
        const string partial =
            """{"copilot_plan":"p","quota_reset_date":"d","quota_snapshots":{"chat":{"entitlement":10,"remaining":5,"percent_remaining":50}}}""";
        await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(partial), out CopilotUsage? usage)).IsTrue();

        var output = new StringWriter();
        CheckUsageReport.Write(usage!, output);
        string text = output.ToString();

        await Assert.That(text).Contains("  Premium: N/A\n");
        await Assert.That(text).Contains("  Chat: 5/10 used (50.0% used, 50.0% remaining)\n");
        await Assert.That(text).Contains("  Completions: N/A\n");
    }

    [Test]
    public async Task AZeroEntitlementGivesZeroPointZeroPercentUsed()
    {
        const string zero =
            """{"copilot_plan":"p","quota_reset_date":"d","quota_snapshots":{"premium_interactions":{"entitlement":0,"remaining":0,"percent_remaining":100}}}""";
        await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(zero), out CopilotUsage? usage)).IsTrue();

        await Assert.That(CheckUsageReport.Summarize("Premium", usage!.Premium))
            .IsEqualTo("Premium: 0/0 used (0.0% used, 100.0% remaining)");
    }

    [Test]
    [Arguments(1.25, "1.3")]
    [Arguments(0.05, "0.1")]
    [Arguments(0.15, "0.1")]
    [Arguments(0.35, "0.3")]
    [Arguments(2.45, "2.5")]
    [Arguments(99.95, "100.0")]
    public async Task ToFixedOneMatchesTheProbedJavaScriptStrings(double value, string expected)
    {
        await Assert.That(CheckUsageReport.ToFixed1(value)).IsEqualTo(expected);
    }

    [Test]
    public async Task PercentagesIgnoreACommaDecimalCurrentCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo commaCulture = CommaDecimalCulture();

        CultureInfo.CurrentCulture = commaCulture;
        try
        {
            var output = new StringWriter();
            await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(FullUsage), out CopilotUsage? usage)).IsTrue();
            CheckUsageReport.Write(usage!, output);

            string text = output.ToString();
            await Assert.That(text).Contains("(1.0% used, 99.0% remaining)");
            await Assert.That(text).Contains("(0.0% used, 100.0% remaining)");
            await Assert.That(text.Contains(",0% used", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Test]
    [Arguments("""{"copilot_plan":"p","quota_reset_date":"d"}""")]
    [Arguments("""{"copilot_plan":"p","quota_snapshots":42}""")]
    [Arguments("""{"copilot_snapshots":{}}""")]
    [Arguments("""{"copilot_plan":"p","quota_snapshots":{"chat":{"entitlement":1}}}""")]
    [Arguments("<html>not json</html>")]
    public async Task AMalformedUsageBodyIsRejected(string body)
    {
        await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(body), out CopilotUsage? usage)).IsFalse();
        await Assert.That(usage).IsNull();
    }

    [Test]
    public async Task TrailingGarbageOrASecondValueIsRejected()
    {
        string[] bodies = [FullUsage + "garbage", FullUsage + "{}", FullUsage + " null", FullUsage + "[]"];
        string results = string.Join(
            '\n',
            bodies.Select(body => CopilotUsage.TryParse(Encoding.UTF8.GetBytes(body), out CopilotUsage? usage)
                ? $"accepted:{usage!.Plan}"
                : "rejected"));

        await Assert.That(results).IsEqualTo("rejected\nrejected\nrejected\nrejected");
    }

    [Test]
    public async Task TrailingWhitespaceAfterTheRootObjectIsAccepted()
    {
        string body = FullUsage + " \t\r\n";
        await Assert.That(CopilotUsage.TryParse(Encoding.UTF8.GetBytes(body), out CopilotUsage? usage)).IsTrue();
        await Assert.That((usage!.Plan, usage.ResetDate, usage.Premium?.Entitlement, usage.Completions?.Remaining))
            .IsEqualTo(("individual", "2026-02-01", 300d, 250d));
    }

    [Test]
    public async Task ToFixedOneMatchesTheGeneratedBunOracles()
    {
        string[] lines = File.ReadAllLines(FixtureJson.FixtureDirectory("CheckUsageCommand", "to-fixed-1.tsv"));
        var mismatches = new List<string>();
        int checkedCount = 0;

        foreach (string line in lines)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = line.Split('\t');
            if (fields.Length != 2)
            {
                mismatches.Add($"malformed fixture line: {line}");
                continue;
            }

            string input = fields[0];
            string expected = fields[1];
            double value = input.StartsWith("bits:", StringComparison.Ordinal)
                ? BitConverter.Int64BitsToDouble(long.Parse(input["bits:".Length..], NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                : double.Parse(input, CultureInfo.InvariantCulture);

            checkedCount++;
            string actual = CheckUsageReport.ToFixed1(value);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                mismatches.Add($"{input}: actual '{actual}' expected '{expected}'");
            }
        }

        await Assert.That(checkedCount).IsGreaterThanOrEqualTo(2000);
        await Assert.That(string.Join('\n', mismatches)).IsEqualTo(string.Empty);
    }

    private static CultureInfo CommaDecimalCulture()
    {
        try
        {
            // With InvariantGlobalization this throws; the clone below keeps the same formatting property.
            CultureInfo german = CultureInfo.GetCultureInfo("de-DE");
            if (german.NumberFormat.NumberDecimalSeparator == ","
                && german.NumberFormat.PercentDecimalSeparator == ",")
            {
                return german;
            }
        }
        catch (CultureNotFoundException)
        {
        }

        var clone = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        clone.NumberFormat.NumberDecimalSeparator = ",";
        clone.NumberFormat.PercentDecimalSeparator = ",";
        return clone;
    }
}
