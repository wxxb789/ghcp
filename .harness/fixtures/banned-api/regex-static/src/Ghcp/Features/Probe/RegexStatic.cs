using BannedRegex = System.Text.RegularExpressions.Regex;

namespace Ghcp.Features.Probe;

public static class RegexStatic
{
    public static void Inspect() => System.Text.RegularExpressions.Regex.EnumerateSplits("a", "b");

    public static BannedRegex? BareType { get; }
}
