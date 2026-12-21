using System.Text.RegularExpressions;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static Regex Create() => new Regex("a");
}
