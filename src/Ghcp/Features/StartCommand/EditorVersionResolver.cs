using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;

namespace Ghcp.Features.StartCommand;

/// <summary>
/// Resolves the editor version the way ghc-proxy v0.12.6 does (<c>src/clients/vscode-client.ts</c>): the
/// remote PKGBUILD probe and the local probe run concurrently, the remote value wins over the local one,
/// which wins over <see cref="CopilotHeaders.FallbackEditorVersion"/>. The result is resolved once per
/// process (a single flight: concurrent first callers share one probe pair).
/// </summary>
public sealed class EditorVersionResolver
{
    public static readonly TimeSpan RemoteDeadline = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan CommandDeadline = TimeSpan.FromSeconds(3);

    /// <summary>Remote body read cap: enough for a PKGBUILD, never unbounded.</summary>
    public const int MaximumRemoteBodyBytes = 1024 * 1024;

    private readonly Uri? _remoteUri;
    private readonly bool _localProbeEnabled;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IEditorInstallProbe _installProbe;
    private readonly IExternalProcessLauncher _processLauncher;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private Task<string>? _resolution;

    public EditorVersionResolver(
        string editorVersionUrl,
        bool localProbeEnabled,
        IHttpClientFactory httpClientFactory,
        IEditorInstallProbe installProbe,
        IExternalProcessLauncher processLauncher,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(editorVersionUrl);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(installProbe);
        ArgumentNullException.ThrowIfNull(processLauncher);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _remoteUri = EditorVersionUrlSetting.TryParse(editorVersionUrl, out Uri? uri, out _) ? uri : null;
        _localProbeEnabled = localProbeEnabled;
        _httpClientFactory = httpClientFactory;
        _installProbe = installProbe;
        _processLauncher = processLauncher;
        _timeProvider = timeProvider;
    }

    public Task<string> ResolveAsync(CancellationToken cancellationToken)
    {
        Task<string> resolution;
        lock (_gate)
        {
            _resolution ??= ResolveCoreAsync();
            resolution = _resolution;
        }

        return resolution.WaitAsync(cancellationToken);
    }

    /// <summary>ghc-proxy's <c>extractVersion</c>: the first trimmed stdout line that is exactly a semver.</summary>
    public static string? ExtractVersion(string standardOutput)
    {
        ArgumentNullException.ThrowIfNull(standardOutput);

        foreach (string line in standardOutput.Split('\n'))
        {
            string trimmed = line.Trim();
            if (IsSemver(trimmed))
            {
                return trimmed;
            }
        }

        return null;
    }

    internal static bool IsSemver(string value)
    {
        ReadOnlySpan<char> span = value;
        if (span.Length > 0 && span[^1] == '\n')
        {
            span = span[..^1];
        }

        int index = 0;
        for (int run = 0; run < 3; run++)
        {
            int start = index;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                index++;
            }

            if (index == start)
            {
                return false;
            }

            if (run < 2)
            {
                if (index >= span.Length || span[index] != '.')
                {
                    return false;
                }

                index++;
            }
        }

        return index == span.Length;
    }

    internal static string? ExtractPkgver(string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        int position = 0;
        while (position <= body.Length - 7)
        {
            int index = body.IndexOf("pkgver=", position, StringComparison.Ordinal);
            if (index < 0)
            {
                return null;
            }

            int start = index + 7;
            int end = start;
            while (end < body.Length && (char.IsAsciiDigit(body[end]) || body[end] == '.'))
            {
                end++;
            }

            if (end > start)
            {
                return body[start..end];
            }

            position = index + 1;
        }

        return null;
    }

    private async Task<string> ResolveCoreAsync()
    {
        Task<string?> remote = _remoteUri is null ? Task.FromResult<string?>(null) : GetRemoteAsync(_remoteUri);
        Task<string?> local = _localProbeEnabled ? GetLocalAsync() : Task.FromResult<string?>(null);

        string?[] values = await Task.WhenAll(remote, local).ConfigureAwait(false);
        return values[0] ?? values[1] ?? CopilotHeaders.FallbackEditorVersion;
    }

    private async Task<string?> GetRemoteAsync(Uri url)
    {
        try
        {
            using var deadline = new CancellationTokenSource(RemoteDeadline, _timeProvider);
            HttpClient client = _httpClientFactory.CreateClient(CopilotHttpClientSetup.EditorVersionClientName);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);

            // ghc-proxy reads the body whatever the status (vscode-client.ts:53-73).
            byte[] body = await ReadCappedAsync(response.Content, MaximumRemoteBodyBytes, deadline.Token)
                .ConfigureAwait(false);
            return ExtractPkgver(Encoding.UTF8.GetString(body));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<string?> GetLocalAsync()
    {
        foreach (string command in _installProbe.VersionCommands)
        {
            string? version = await GetVersionFromCommandAsync(command).ConfigureAwait(false);
            if (version is not null)
            {
                return version;
            }
        }

        return GetVersionFromPackageJson();
    }

    private async Task<string?> GetVersionFromCommandAsync(string command)
    {
        try
        {
            ExternalProcessResult result = await _processLauncher.RunAsync(
                command,
                ["--version"],
                CommandDeadline,
                CancellationToken.None).ConfigureAwait(false);

            return !result.TimedOut && result.ExitCode == 0 ? ExtractVersion(result.StandardOutput) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? GetVersionFromPackageJson()
    {
        foreach (string candidate in _installProbe.PackageJsonCandidates)
        {
            string? version = TryReadPackageVersion(candidate);
            if (version is not null)
            {
                return version;
            }
        }

        return null;
    }

    private static string? TryReadPackageVersion(string candidate)
    {
        string text;
        try
        {
            text = File.ReadAllText(candidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("version", out JsonElement version)
                || version.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string? value = version.GetString();
            if (string.IsNullOrEmpty(value) || !IsPrintableAscii(value))
            {
                return null;
            }

            return value;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Only printable ASCII reaches a header: a control character is a header-injection risk, and any
    // non-ASCII character makes HttpClient reject the value on every request. Such a file is skipped,
    // so the remote value or the constant wins instead of a per-request outage; no realistic install
    // has one.
    private static bool IsPrintableAscii(string value)
    {
        foreach (char c in value)
        {
            if (c < 0x20 || c > 0x7e)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<byte[]> ReadCappedAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[16 * 1024];
        using var collected = new MemoryStream();

        while (collected.Length < maximumBytes)
        {
            int remaining = maximumBytes - (int)collected.Length;
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return collected.ToArray();
            }

            collected.Write(buffer, 0, read);
        }

        return collected.ToArray();
    }
}
