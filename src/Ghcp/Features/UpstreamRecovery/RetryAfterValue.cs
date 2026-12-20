using System.Globalization;

namespace Ghcp.Features.UpstreamRecovery;

public static class RetryAfterValue
{
    public static bool TryParse(string? value, DateTimeOffset? upstreamDate, DateTimeOffset now, out long ms)
        => TryParse(value, (upstreamDate ?? now).ToUnixTimeMilliseconds(), out ms);

    internal static bool TryParse(string? value, long referenceMilliseconds, out long ms)
    {
        ReadOnlySpan<char> text = value.AsSpan().Trim(" \t\r\n");
        int digits = CountDigits(text);
        if (digits > 0 && (digits == text.Length
            || (text[digits] == '.' && digits + 1 < text.Length
                && CountDigits(text[(digits + 1)..]) == text.Length - digits - 1)))
        {
            // Validate the grammar separately, then use the runtime's correctly rounded IEEE
            // conversion before multiplying and taking the ceiling, as the reference does.
            if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
                && double.IsFinite(seconds * 1000))
            {
                ms = long.CreateSaturating(Math.Ceiling(seconds * 1000));
                return true;
            }
        }
        else if (ParseFixDate(text) is { } retryAt)
        {
            ms = Math.Max(0, retryAt - referenceMilliseconds);
            return true;
        }

        ms = 0;
        return false;
    }

    public static string Format(long ms) =>
        (ms <= 0 ? 0 : ms / 1000 + (ms % 1000 == 0 ? 0 : 1)).ToString(CultureInfo.InvariantCulture);

    internal static long? ParseUpstreamDate(string? value)
    {
        ReadOnlySpan<char> text = value.AsSpan().Trim();
        if (ParseFixDate(text) is { } fixDate)
        {
            return fixDate;
        }

        // A time without a date does not parse in the reference. Do not let the BCL
        // fill in the system's current date when the caller supplied a virtual clock.
        const DateTimeStyles styles = DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, styles, out DateTime date) && date.Date != DateTime.MinValue
            ? new DateTimeOffset(date).ToUnixTimeMilliseconds()
            : null;
    }

    private static long? ParseFixDate(ReadOnlySpan<char> text)
    {
        if (text.Length != 29 || text[3..5] is not ", " || text[7] != ' ' || text[11] != ' '
            || text[16] != ' ' || text[19] != ':' || text[22] != ':' || text[25..] is not " GMT"
            || text[..3] is not ("Mon" or "Tue" or "Wed" or "Thu" or "Fri" or "Sat" or "Sun"))
        {
            return null;
        }

        int month = text[8..11] switch
        {
            "Jan" => 1,
            "Feb" => 2,
            "Mar" => 3,
            "Apr" => 4,
            "May" => 5,
            "Jun" => 6,
            "Jul" => 7,
            "Aug" => 8,
            "Sep" => 9,
            "Oct" => 10,
            "Nov" => 11,
            "Dec" => 12,
            _ => 0,
        };
        int day = ReadDigits(text[5..7]);
        int year = ReadDigits(text[12..16]);
        int hour = ReadDigits(text[17..19]);
        int minute = ReadDigits(text[20..22]);
        int second = ReadDigits(text[23..25]);
        if (month == 0 || day is < 1 or > 31 || year < 0 || hour is < 0 or > 24
            || minute is < 0 or > 59 || second < 0)
        {
            return null;
        }

        // Bun Date.parse ignores the weekday, rolls dates such as February 31 into March,
        // treats seconds 60–99 as zero, and allows hour 24 only at midnight
        // (probes rq3 and transport-fixdate-seconds against a2ace26).
        second = second < 60 ? second : 0;
        if (hour == 24 && (minute != 0 || second != 0))
        {
            return null;
        }

        if (year < 100)
        {
            year += year < 50 ? 2000 : 1900;
        }

        // Add in Unix milliseconds so even December 9999 can roll forward without overflow.
        long monthStart = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        return monthStart + (((day - 1L) * 24 + hour) * 3600 + minute * 60 + second) * 1000;
    }

    private static int CountDigits(ReadOnlySpan<char> text)
    {
        int count = 0;
        while (count < text.Length && char.IsAsciiDigit(text[count]))
        {
            count++;
        }

        return count;
    }

    private static int ReadDigits(ReadOnlySpan<char> text)
    {
        int result = 0;
        foreach (char digit in text)
        {
            if (!char.IsAsciiDigit(digit))
            {
                return -1;
            }

            result = result * 10 + digit - '0';
        }

        return result;
    }
}
