namespace Ghcp.Platform.Windows;

internal interface IM365TokenBroker { }

internal sealed class WinRtM365TokenBroker : IM365TokenBroker
{
    internal static string DescribeBroker() => "test";
}

internal static class BrokerFactory
{
    internal static IM365TokenBroker Create() => new WinRtM365TokenBroker();
}
