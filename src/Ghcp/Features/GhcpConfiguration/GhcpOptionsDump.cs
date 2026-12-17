using System.Globalization;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The --verbose dump: one line per option as `name=value (source)`; URL user info is masked.</summary>
public static class GhcpOptionsDump
{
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
        WriteLine(writer, "editorVersionUrl", MaskUserInfo(options.EditorVersionUrl.Value), options.EditorVersionUrl.Source);
        WriteLine(
            writer,
            "editorVersionLocalProbe",
            options.EditorVersionLocalProbe.Value ? "true" : "false",
            options.EditorVersionLocalProbe.Source);
        WriteLine(writer, "modelFallback.claudeOpus", Fallback(options.ModelFallback.ClaudeOpus, ModelFallbackSelection.DefaultClaudeOpus), options.ModelFallback.ClaudeOpus.Source);
        WriteLine(writer, "modelFallback.claudeSonnet", Fallback(options.ModelFallback.ClaudeSonnet, ModelFallbackSelection.DefaultClaudeSonnet), options.ModelFallback.ClaudeSonnet.Source);
        WriteLine(writer, "modelFallback.claudeHaiku", Fallback(options.ModelFallback.ClaudeHaiku, ModelFallbackSelection.DefaultClaudeHaiku), options.ModelFallback.ClaudeHaiku.Source);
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

    public static string MaskUserInfo(Uri uri)
    {
        if (uri.UserInfo.Length == 0)
        {
            return uri.AbsoluteUri;
        }

        var builder = new UriBuilder(uri) { UserName = "***", Password = string.Empty };
        return builder.Uri.AbsoluteUri;
    }

    /// <summary>
    /// Masks user info in a URL <em>string</em>, including one the parser rejects: the value reaches the dump
    /// before 0004b validates it, so an unparsable credential still must not be printed.
    /// </summary>
    public static string MaskUserInfo(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            return MaskUserInfo(uri);
        }

        int at = value.LastIndexOf('@');
        if (at <= 0)
        {
            return value;
        }

        int authorityStart = value.IndexOf("//", StringComparison.Ordinal);
        if (authorityStart < 0)
        {
            return value.AsSpan(0, at).Contains(':') ? "***" + value[at..] : value;
        }

        int start = authorityStart + 2;
        int authorityEnd = value.AsSpan(start).IndexOfAny('/', '?', '#');
        int end = authorityEnd < 0 ? value.Length : start + authorityEnd;
        return at >= start && at < end ? string.Concat(value.AsSpan(0, start), "***", value.AsSpan(at)) : value;
    }

    private static string Fallback(Sourced<string?> value, string defaultName) => value.Value ?? defaultName;

    private static void WriteLine(TextWriter writer, string name, string value, GhcpOptionSource source) =>
        writer.WriteLine($"ghcp: debug: {name}={value} ({SourceName(source)})");
}
