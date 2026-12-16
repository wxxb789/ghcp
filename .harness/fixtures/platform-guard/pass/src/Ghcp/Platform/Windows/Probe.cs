using System;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

public static class Probe
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsMacOs => OperatingSystem.IsMacOS();

    public static string Description => RuntimeInformation.OSDescription;
}
