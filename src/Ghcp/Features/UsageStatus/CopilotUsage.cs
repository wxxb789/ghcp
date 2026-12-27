using System.Text.Json;

namespace Ghcp.Features.UsageStatus;

/// <summary>
/// The fields of ghc-proxy's <c>CopilotUsageResponse</c> (types/github.ts:41-52) that
/// <c>check-usage</c> reads. A missing snapshot key is N/A; a snapshot object must carry its three
/// numbers, and a missing <c>quota_snapshots</c> object is a parse failure (ghc-proxy throws).
/// </summary>
public sealed record CopilotUsage(
    string? Plan,
    string? ResetDate,
    CopilotQuota? Premium,
    CopilotQuota? Chat,
    CopilotQuota? Completions)
{
    public static bool TryParse(ReadOnlySpan<byte> body, out CopilotUsage? usage)
    {
        usage = null;
        string? plan = null;
        string? resetDate = null;
        CopilotQuota? premium = null;
        CopilotQuota? chat = null;
        CopilotQuota? completions = null;
        bool sawSnapshots = false;

        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("copilot_plan"))
                {
                    if (!TryReadString(ref reader, out plan))
                    {
                        return false;
                    }
                }
                else if (reader.ValueTextEquals("quota_reset_date"))
                {
                    if (!TryReadString(ref reader, out resetDate))
                    {
                        return false;
                    }
                }
                else if (reader.ValueTextEquals("quota_snapshots"))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    {
                        return false;
                    }

                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        if (reader.ValueTextEquals("premium_interactions"))
                        {
                            if (!TryReadQuota(ref reader, out premium))
                            {
                                return false;
                            }
                        }
                        else if (reader.ValueTextEquals("chat"))
                        {
                            if (!TryReadQuota(ref reader, out chat))
                            {
                                return false;
                            }
                        }
                        else if (reader.ValueTextEquals("completions"))
                        {
                            if (!TryReadQuota(ref reader, out completions))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }

                    sawSnapshots = true;
                }
                else
                {
                    reader.Skip();
                }
            }

            if (!sawSnapshots
                || reader.TokenType != JsonTokenType.EndObject
                || reader.Read())
            {
                return false;
            }

            usage = new CopilotUsage(plan, resetDate, premium, chat, completions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadString(ref Utf8JsonReader reader, out string? value)
    {
        value = null;
        if (!reader.Read())
        {
            return false;
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return true;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            return false;
        }

        value = reader.GetString();
        return true;
    }

    private static bool TryReadQuota(ref Utf8JsonReader reader, out CopilotQuota? quota)
    {
        quota = null;
        if (!reader.Read())
        {
            return false;
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return true;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        double? entitlement = null;
        double? remaining = null;
        double? percentRemaining = null;
        bool? unlimited = null;
        bool? overagePermitted = null;

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("entitlement"))
            {
                if (!TryReadNumber(ref reader, out entitlement))
                {
                    return false;
                }
            }
            else if (reader.ValueTextEquals("remaining"))
            {
                if (!TryReadNumber(ref reader, out remaining))
                {
                    return false;
                }
            }
            else if (reader.ValueTextEquals("percent_remaining"))
            {
                if (!TryReadNumber(ref reader, out percentRemaining))
                {
                    return false;
                }
            }
            else if (reader.ValueTextEquals("unlimited"))
            {
                unlimited = TryReadOptionalBool(ref reader);
            }
            else if (reader.ValueTextEquals("overage_permitted"))
            {
                overagePermitted = TryReadOptionalBool(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        if (entitlement is not double total || remaining is not double left || percentRemaining is not double percent)
        {
            return false;
        }

        quota = new CopilotQuota(total, left, percent, unlimited, overagePermitted);
        return true;
    }

    private static bool? TryReadOptionalBool(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.True)
        {
            return true;
        }

        if (reader.TokenType == JsonTokenType.False)
        {
            return false;
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        reader.Skip();
        return null;
    }

    private static bool TryReadNumber(ref Utf8JsonReader reader, out double? value)
    {
        value = null;
        if (!reader.Read())
        {
            return false;
        }

        if (reader.TokenType == JsonTokenType.Null)
        {
            return true;
        }

        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out double number))
        {
            return false;
        }

        value = number;
        return true;
    }
}
