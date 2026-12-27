using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.RequestLog;

namespace Ghcp.Features.RequestConsoleLog;

/// <summary>Formats structured recovery events with the reference routine-event suppression.</summary>
public sealed class RecoveryEventLog
{
    private readonly TextWriter? _writer;

    public RecoveryEventLog(TextWriter? writer) => _writer = writer;

    public static bool IsRoutine(RecoveryEvent fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return fields.Event == "cooldown"
            || (fields.Event == "grant" && fields.QueueWaitMs == 0)
            || (fields.Event == "retry" && fields.Status is not null && fields.Decision == "retry");
    }

    public void Write(RecoveryEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (IsRoutine(input))
        {
            return;
        }

        if (_writer is null)
        {
            return;
        }

        var fields = input with
        {
            AccountName = input.AccountName is null
                ? null
                : RequestLogSanitizer.SanitizeAccountName(input.AccountName),
            CallerRequestId = RequestLogSanitizer.SanitizeCallerRequestId(input.CallerRequestId),
        };
        _writer.WriteLine(Format(fields));
    }

    public static string Format(RecoveryEvent fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        string kind = fields.Status == 429
            ? "rate limit"
            : fields.Status == 529 ? "overload" : "recovery";
        bool includeQueueState = fields.Event is "admission" or "grant";
        var parts = new List<string>(18)
        {
            $"Upstream {kind}",
            fields.Decision ?? fields.Event,
        };
        if (!string.IsNullOrEmpty(fields.AccountName))
        {
            parts.Add($"account={Escape(fields.AccountName)}");
        }

        if (fields.Status is int status)
        {
            parts.Add($"status={status}");
        }

        if (!string.IsNullOrEmpty(fields.EffectiveModel))
        {
            parts.Add($"model={Escape(fields.EffectiveModel)}");
        }

        if (!string.IsNullOrEmpty(fields.Scope))
        {
            parts.Add($"scope={fields.Scope}");
        }

        if (fields.RetryCount is int retryCount)
        {
            parts.Add($"retry={retryCount}");
        }

        if (!string.IsNullOrEmpty(fields.ConnectionClass))
        {
            parts.Add($"connection={fields.ConnectionClass}");
        }

        if (fields.DelayMs is long delayMs)
        {
            parts.Add($"wait={RequestConsoleLogWriter.FormatDurationMs(delayMs)}");
        }

        if (!string.IsNullOrEmpty(fields.DelaySource))
        {
            parts.Add($"source={fields.DelaySource}");
        }

        if (fields.QueueWaitMs is long queueWaitMs && queueWaitMs > 0)
        {
            parts.Add($"queueWait={RequestConsoleLogWriter.FormatDurationMs(queueWaitMs)}");
        }

        if (includeQueueState && fields.ActiveSlots is int active && fields.MaxSlots is int max)
        {
            parts.Add($"slots={active}/{max}");
        }

        if (includeQueueState && fields.PendingDepth is int pending && fields.MaxPendingDepth is int maxPending)
        {
            parts.Add($"queue={pending}/{maxPending}");
        }

        if (fields.RemainingBudgetMs is long remaining)
        {
            parts.Add($"budget={RequestConsoleLogWriter.FormatDurationMs(remaining)}");
        }

        string rid = fields.RequestId.Length <= 8 ? fields.RequestId : fields.RequestId[..8];
        parts.Add($"rid={rid}");
        return string.Join(' ', parts);
    }

    private static string Escape(string value)
    {
        string encoded = System.Text.Json.JsonEncodedText.Encode(value).ToString();
        return encoded;
    }
}
