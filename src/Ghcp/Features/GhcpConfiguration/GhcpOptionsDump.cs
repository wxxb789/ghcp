using System.Globalization;
using System.Text;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// The --verbose dump: one line per option as `name=value (source)`; a URL is rebuilt from an allowlist of
/// components, so neither user info nor a query or fragment is printed.
/// </summary>
public static class GhcpOptionsDump
{
    private const string Redacted = "<redacted>";

    public static void Write(
        GhcpOptions options,
        bool gitHubTokenPresent,
        GhcpOptionSource gitHubTokenSource,
        TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(writer);

        WriteLine(writer, "port", options.Port.Value.ToString(CultureInfo.InvariantCulture), options.Port.Source);
        WriteLine(writer, "host", options.Host.Value, options.Host.Source);
        WriteLine(writer, "accountType", options.AccountType.Value, options.AccountType.Source);
        WriteLine(writer, "verbose", options.Verbose.Value ? "true" : "false", options.Verbose.Source);
        WriteLine(writer, "upstreamProxyMode", options.UpstreamProxyMode.Value.ToString(), options.UpstreamProxyMode.Source);
        WriteLine(writer, "githubApiBaseUrl", MaskUserInfo(options.GitHubApiBaseUrl.Value), options.GitHubApiBaseUrl.Source);
        WriteLine(writer, "githubBaseUrl", MaskUserInfo(options.GitHubBaseUrl.Value), options.GitHubBaseUrl.Source);
        WriteLine(writer, "extraCaCertsPath", options.ExtraCaCertsPath.Value ?? "<unset>", options.ExtraCaCertsPath.Source);
        WriteLine(writer, "editorVersionUrl", MaskUserInfo(options.EditorVersionUrl.Value), options.EditorVersionUrl.Source);
        WriteLine(
            writer,
            "editorVersionLocalProbe",
            options.EditorVersionLocalProbe.Value ? "true" : "false",
            options.EditorVersionLocalProbe.Source);
        WriteLine(writer, "modelFallback.claudeOpus", Fallback(options.ModelFallback.ClaudeOpus, ModelFallbackSelection.DefaultClaudeOpus), options.ModelFallback.ClaudeOpus.Source);
        WriteLine(writer, "modelFallback.claudeSonnet", Fallback(options.ModelFallback.ClaudeSonnet, ModelFallbackSelection.DefaultClaudeSonnet), options.ModelFallback.ClaudeSonnet.Source);
        WriteLine(writer, "modelFallback.claudeHaiku", Fallback(options.ModelFallback.ClaudeHaiku, ModelFallbackSelection.DefaultClaudeHaiku), options.ModelFallback.ClaudeHaiku.Source);
        WriteInteger(writer, "upstreamQueueConcurrency", options.UpstreamQueueConcurrency);
        WriteInteger(writer, "upstreamQueueMaxRetries", options.UpstreamQueueMaxRetries);
        WriteInteger(writer, "upstreamRecoveryBudgetSeconds", options.UpstreamRecoveryBudgetSeconds);
        WriteInteger(writer, "upstreamQueueBaseDelaySeconds", options.UpstreamQueueBaseDelaySeconds);
        WriteInteger(writer, "upstreamQueueMaxDelaySeconds", options.UpstreamQueueMaxDelaySeconds);
        WriteInteger(writer, "upstreamTimeoutSeconds", options.UpstreamTimeoutSeconds);
        WriteLine(
            writer,
            "idleTimeoutSeconds",
            options.IdleTimeoutSeconds.Value?.ToString(CultureInfo.InvariantCulture) ?? "<Kestrel default>",
            options.IdleTimeoutSeconds.Source);
        WriteInteger(writer, "rateLimitSeconds", options.RateLimitSeconds);
        WriteLine(writer, "wait", options.Wait.Value ? "true" : "false", options.Wait.Source);
        WriteLine(writer, "manual", options.Manual.Value ? "true" : "false", options.Manual.Source);
        WriteLine(
            writer,
            "dumpFailedPayloads",
            options.DumpFailedPayloads.Value ? "true" : "false",
            options.DumpFailedPayloads.Source);
        WriteLine(writer, "githubToken", gitHubTokenPresent ? "<set>" : "<unset>", gitHubTokenSource);
    }

    public static string SourceName(GhcpOptionSource source) => source switch
    {
        GhcpOptionSource.Default => "default",
        GhcpOptionSource.ConfigFile => "config.json",
        GhcpOptionSource.Environment => "environment",
        GhcpOptionSource.CommandLine => "command line",
        GhcpOptionSource.Store => "store",
        GhcpOptionSource.DeviceFlow => "device flow",
        _ => "unknown",
    };

    /// <summary>
    /// The only way a URL <em>string</em> reaches the console. The value arrives unvalidated (0004b validates
    /// <c>editorVersionUrl</c>), so the printable form is built from an allowlist: a value that does not parse
    /// as an absolute <c>http</c>/<c>https</c> URL — including a relative value, a file or UNC path and an
    /// opaque scheme such as <c>urn:</c> — is printed as <c>&lt;redacted&gt;</c>, because outside a
    /// hierarchical authority no string scan can locate a credential.
    /// </summary>
    public static string MaskUserInfo(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ? MaskUserInfo(uri) : Redacted;
    }

    /// <summary>
    /// Masks a parsed URL by assembling the printable parts only: scheme, masked user info, host, non-default
    /// port, path, and a placeholder for a query or fragment. The original text is never reused.
    /// </summary>
    private static string MaskUserInfo(Uri uri)
    {
        if (!IsPrintable(uri))
        {
            return Redacted;
        }

        var text = new StringBuilder();
        text.Append(uri.Scheme).Append("://");
        if (uri.UserInfo.Length != 0)
        {
            text.Append("***@");
        }

        if (uri.HostNameType == UriHostNameType.IPv6)
        {
            text.Append('[').Append(uri.IdnHost).Append(']');
        }
        else
        {
            text.Append(uri.IdnHost);
        }

        if (!uri.IsDefaultPort)
        {
            text.Append(':').Append(uri.Port.ToString(CultureInfo.InvariantCulture));
        }

        text.Append(uri.AbsolutePath);
        if (uri.Query.Length != 0)
        {
            text.Append("?<redacted>");
        }

        if (uri.Fragment.Length != 0)
        {
            text.Append("#<redacted>");
        }

        return text.ToString();
    }

    private static bool IsPrintable(Uri uri) =>
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !uri.IsFile && !uri.IsUnc;

    private static string Fallback(Sourced<string?> value, string defaultName) => value.Value ?? defaultName;

    private static void WriteInteger<T>(TextWriter writer, string name, Sourced<T> option) where T : struct, IFormattable =>
        WriteLine(writer, name, option.Value.ToString(null, CultureInfo.InvariantCulture), option.Source);

    private static void WriteLine(TextWriter writer, string name, string value, GhcpOptionSource source) =>
        writer.WriteLine($"ghcp: debug: {name}={value} ({SourceName(source)})");
}
