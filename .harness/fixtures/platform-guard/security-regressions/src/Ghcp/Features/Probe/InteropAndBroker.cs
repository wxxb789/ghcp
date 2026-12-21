using Native = System.Runtime.InteropServices.NativeLibrary;
using Ghcp.Platform.Windows;
using static Ghcp.Platform.Windows.WinRtM365TokenBroker;

namespace Ghcp.Features.Probe;

internal static class InteropAndBroker
{
    internal static Type NativeType() => typeof(Native);
    internal static string StaticBrokerMember() => DescribeBroker();
    internal static WinRtM365TokenBroker TargetTypedBroker() =>
        new();
    internal static object InferredBrokerSeam() => BrokerFactory.Create();

    [DllImport]
    internal static int ManagedCode() => 0;

    private sealed class DllImportAttribute : Attribute { }
}
