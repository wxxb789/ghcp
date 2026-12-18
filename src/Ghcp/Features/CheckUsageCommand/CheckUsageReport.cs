using System.Globalization;
using System.Numerics;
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
    /// ECMA-262 <c>Number.prototype.toFixed(1)</c>: pick the integer <c>n</c> minimizing
    /// <c>|n / 10 - x|</c> over the exact binary value of the double, with ties choosing the larger
    /// <c>n</c>. The exact mantissa and exponent make the result independent of the current culture.
    /// </summary>
    public static string ToFixed1(double value) => FormatToFixed1(value);

    private static string FormatToFixed1(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "Infinity" : "-Infinity";
        }

        bool negative = value < 0;
        double magnitude = negative ? -value : value;
        if (magnitude >= 1e21)
        {
            return (negative ? "-" : string.Empty) + ToJavaScriptExponential(magnitude);
        }

        BigInteger tenths = RoundToTenths(magnitude);
        string digits = tenths.ToString(CultureInfo.InvariantCulture);
        string formatted = digits.Length == 1
            ? $"0.{digits}"
            : $"{digits[..^1]}.{digits[^1]}";
        return negative ? "-" + formatted : formatted;
    }

    private static BigInteger RoundToTenths(double magnitude)
    {
        long bits = BitConverter.DoubleToInt64Bits(magnitude);
        int exponentBits = (int)((bits >> 52) & 0x7FF);
        long fractionBits = bits & 0x000F_FFFF_FFFF_FFFFL;
        if (exponentBits == 0 && fractionBits == 0)
        {
            return BigInteger.Zero;
        }

        ulong mantissa = exponentBits == 0
            ? (ulong)fractionBits
            : (ulong)fractionBits | (1UL << 52);
        int exponent = exponentBits == 0 ? -1074 : exponentBits - 1075;
        BigInteger numerator = new BigInteger(mantissa) * 10;
        if (exponent >= 0)
        {
            return numerator << exponent;
        }

        BigInteger denominator = BigInteger.One << -exponent;
        BigInteger quotient = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
        return remainder * 2 >= denominator ? quotient + 1 : quotient;
    }

    private static string ToJavaScriptExponential(double magnitude)
    {
        string text = magnitude.ToString("R", CultureInfo.InvariantCulture);
        int marker = text.IndexOf('E');
        if (marker < 0)
        {
            return text;
        }

        string mantissa = text[..marker];
        int exponent = int.Parse(text[(marker + 1)..], CultureInfo.InvariantCulture);
        string sign = exponent < 0 ? "-" : "+";
        return mantissa + "e" + sign + Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
