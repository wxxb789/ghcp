using System.Runtime.InteropServices;

namespace Ghcp.Features.Probe;

internal static partial class Probe
{
    [LibraryImport("kernel32.dll")]
    internal static partial nint GetConsoleWindow();
}
