using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.FailedPayloadDump;

/// <summary>
/// Best-effort writer for <c>&lt;app dir&gt;/dumps/400-&lt;timestamp&gt;.json</c>. Every failure is
/// swallowed after a bounded warning, so the upstream error path is never changed or delayed
/// meaningfully, and neither payloads nor paths are logged.
/// </summary>
public sealed partial class FailedPayloadDump
{
    private readonly IAppDataLocation _location;
    private readonly IOwnerOnlyFileStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<FailedPayloadDump> _logger;

    public FailedPayloadDump(
        IAppDataLocation location,
        IOwnerOnlyFileStore store,
        TimeProvider time,
        bool enabled,
        ILogger<FailedPayloadDump> logger)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        _location = location;
        _store = store;
        _time = time;
        Enabled = enabled;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public bool Enabled { get; }

    /// <summary>The dispatch hook: eligible failures are written before the terminal exception is thrown.</summary>
    public async ValueTask DumpAsync(UpstreamFailedPayload failure, CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            DateTimeOffset timestamp = _time.GetUtcNow();
            byte[]? document = FailedPayloadDumpWriter.Build(failure, timestamp);
            if (document is null)
            {
                return;
            }

            string directory = Path.Combine(_location.GetAppDirectory(), FailedPayloadDumpWriter.DirectoryName);
            _store.EnsureDirectory(directory);
            string path = Path.Combine(directory, FailedPayloadDumpWriter.FileName(timestamp));
            await _store.WriteAtomicallyAsync(
                path,
                async (stream, token) => await stream.WriteAsync(document, token),
                cancellationToken);
            await PruneAsync(directory, cancellationToken);
            LogDumped(_logger, Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client went away: there is nothing to report and the request is already failing.
        }
        catch (Exception exception)
        {
            // A dump never reaches the client and never fails the request. The type name is bounded and
            // carries no payload, path or header text.
            LogSkipped(_logger, exception.GetType().Name);
        }
    }

    private async Task PruneAsync(string directory, CancellationToken cancellationToken)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            IReadOnlyList<string> expired = FailedPayloadDumpWriter.Expired(
                Directory.EnumerateFiles(directory).Select(static path => Path.GetFileName(path)));
            foreach (string name in expired)
            {
                await _store.DeleteIfExistsAsync(Path.Combine(directory, name), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancellation during best-effort pruning is not a dump failure.
        }
        catch (Exception exception)
        {
            LogSkipped(_logger, exception.GetType().Name);
        }
    }
}
