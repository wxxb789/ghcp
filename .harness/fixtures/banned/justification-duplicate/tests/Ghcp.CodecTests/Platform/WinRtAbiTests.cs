using System.Diagnostics.CodeAnalysis;

namespace Ghcp.CodecTests.Platform;

internal static class WinRtAbiTests
{
    [SuppressMessage("ApiDesign", "RS0030", Justification = "existing test exception")]
    [SuppressMessage("ApiDesign", "RS0030", Justification = "same member, second exception")]
    private static void ReadInterop(string header) { }
}
