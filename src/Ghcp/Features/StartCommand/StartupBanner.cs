namespace Ghcp.Features.StartCommand;

/// <summary>
/// ghc-proxy startup-banner.ts:9-34 byte for byte with `ghcp` for the proxy name. Colours are
/// consola 3.4.2 colorize: dim ESC[2m..ESC[22m, bold ESC[1m..ESC[22m, cyan ESC[36m..ESC[39m.
/// </summary>
public static class StartupBanner
{
    private const string DimOpen = "\u001b[2m";
    private const string BoldOpen = "\u001b[1m";
    private const string CyanOpen = "\u001b[36m";
    private const string Close = "\u001b[22m";
    private const string CyanClose = "\u001b[39m";

    public static void Write(TextWriter writer, StartupBannerInput input, bool color)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(input);
        writer.Write(Render(input, color));
        writer.Write('\n');
    }

    public static string Render(StartupBannerInput input, bool color)
    {
        ArgumentNullException.ThrowIfNull(input);

        string[] lines =
        [
            $"ghcp v{input.Version}",
            string.Empty,
            Info("Account", input.Account, color),
            Info("Endpoint", input.Endpoint, color),
            Info("Dashboard", input.DashboardUrl, color),
            Info("Local Proxy", Cyan(input.LocalProxy, color), color),
            string.Empty,
            "  " + Bold("Fallbacks", color),
            "    " + Dim("claude-opus-*", color) + "    -> " + input.Fallbacks.ClaudeOpus,
            "    " + Dim("claude-sonnet-*", color) + "  -> " + input.Fallbacks.ClaudeSonnet,
            "    " + Dim("claude-haiku-*", color) + "   -> " + input.Fallbacks.ClaudeHaiku,
        ];

        return string.Join("\n", lines);
    }

    private static string Info(string label, string value, bool color) =>
        "  " + Dim(label.PadRight(12), color) + value;

    private static string Dim(string text, bool color) =>
        color ? DimOpen + text + Close : text;

    private static string Bold(string text, bool color) =>
        color ? BoldOpen + text + Close : text;

    private static string Cyan(string text, bool color) =>
        color ? CyanOpen + text + CyanClose : text;
}
