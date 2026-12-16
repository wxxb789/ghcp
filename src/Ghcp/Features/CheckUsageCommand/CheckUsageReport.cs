using System.Globalization;
using Ghcp.Features.UsageStatus;

namespace Ghcp.Features.CheckUsageCommand;

/// <summary>
/// ghc-proxy's <c>src/check-usage.ts</c> quota summary as plain stdout lines (it uses
/// <c>consola.box</c>): the same content, one line per field, no box drawing.
/// </summary>
public static class CheckUsageReport
{
    public static void Write(CopilotUsage usage, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(usage);
        ArgumentNullException.ThrowIfNull(output);

        // One LF-terminated line per field on every OS: the smoke and HostTests compare exact lines.
        output.Write(
            $"Copilot Usage (plan: {usage.Plan ?? string.Empty})\n"
            + $"Quota resets: {usage.ResetDate ?? string.Empty}\n"
            + "\n"
            + "Quotas:\n"
            + "  " + Summarize("Premium", usage.Premium) + "\n"
            + "  " + Summarize("Chat", usage.Chat) + "\n"
            + "  " + Summarize("Completions", usage.Completions) + "\n");
    }

    public static string Summarize(string name, CopilotQuota? snapshot)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (snapshot is null)
        {
            return $"{name}: N/A";
        }

        double total = snapshot.Entitlement;
        double used = total - snapshot.Remaining;
        double percentUsed = total > 0 ? used / total * 100 : 0;

        return $"{name}: {Number(used)}/{Number(total)} used "
            + $"({ToFixed1(percentUsed)}% used, {ToFixed1(snapshot.PercentRemaining)}% remaining)";
    }

    /// <summary>
    /// JavaScript's <c>Number.prototype.toFixed(1)</c> for the probed inputs: the exact double is
    /// rounded half away from zero (1.25 -> "1.3"), where .NET's <c>ToString("F1")</c> gives "1.2".
    /// </summary>
    public static string ToFixed1(double value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("F1", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
