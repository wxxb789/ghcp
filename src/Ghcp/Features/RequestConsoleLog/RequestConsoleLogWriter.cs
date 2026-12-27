using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.RequestLog;

namespace Ghcp.Features.RequestConsoleLog;

/// <summary>Formats reference-style access lines; writes debug 2xx lines only in verbose mode.</summary>
public sealed class RequestConsoleLogWriter
{
    private readonly TextWriter? _stdout;
    private readonly TextWriter? _stderr;
    private readonly bool _verbose;

    public RequestConsoleLogWriter(TextWriter? stdout, TextWriter? stderr, bool verbose)
    {
        _stdout = stdout;
        _stderr = stderr;
        _verbose = verbose;
    }

    public bool Verbose => _verbose;

    public void WriteRequest(
        ObservedRequest request,
        string method,
        string rawUrl,
        string? callerRequestId = null,
        string? accountName = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        int status = request.Status ?? 200;
        if (status < 400 && !_verbose)
        {
            return;
        }

        string line = FormatRequestLine(request, method, rawUrl, callerRequestId, accountName);
        if (status >= 400)
        {
            _stderr?.WriteLine(line);
        }
        else
        {
            _stdout?.WriteLine(line);
        }
    }

    public string FormatRequestLine(
        ObservedRequest request,
        string method,
        string rawUrl,
        string? callerRequestId = null,
        string? accountName = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        string path = FormatPath(rawUrl);
        string duration = FormatDurationMs(request.DurationMs);
        string line = $"<- {method} {path} {request.Status ?? 200} {duration}{FormatModelMapping(request)}";
        string account = RequestLogSanitizer.SanitizeAccountName(accountName ?? request.AccountName);
        if (account.Length > 0)
        {
            line += $" account={account}";
        }

        string rid = request.RequestId.Length <= 8 ? request.RequestId : request.RequestId[..8];
        if (rid.Length > 0)
        {
            line += $" rid={rid}";
        }

        string? caller = RequestLogSanitizer.SanitizeCallerRequestId(callerRequestId);
        if (caller is not null)
        {
            line += $" callerRid={caller}";
        }

        return line;
    }

    public void WriteRecovery(RecoveryEventLog recoveryLog, RecoveryEvent recoveryEvent)
    {
        ArgumentNullException.ThrowIfNull(recoveryLog);
        ArgumentNullException.ThrowIfNull(recoveryEvent);
        recoveryLog.Write(recoveryEvent);
    }

    private static string FormatModelMapping(ObservedRequest request)
    {
        if (string.IsNullOrEmpty(request.RequestedModel) && request.ModelTransforms.Count == 0)
        {
            return string.Empty;
        }

        string original = string.IsNullOrEmpty(request.RequestedModel) ? "-" : request.RequestedModel;
        var builder = new System.Text.StringBuilder(" model=");
        builder.Append(original);
        foreach (ObservedModelTransform step in request.ModelTransforms)
        {
            builder.Append(" -[").Append(step.Tag).Append("]-> ").Append(step.To);
        }

        return builder.ToString();
    }

    private static string FormatPath(string rawUrl)
    {
        if (Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
        {
            return uri.PathAndQuery;
        }

        return rawUrl;
    }

    internal static string FormatDurationMs(long milliseconds)
    {
        if (milliseconds < 1000)
        {
            return $"{milliseconds}ms";
        }

        return $"{(milliseconds + 500) / 1000}s";
    }
}
