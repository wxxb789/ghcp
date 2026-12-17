using System;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

public static class Probe
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsMacOs => OperatingSystem.IsMacOS();

    public static string Description => RuntimeInformation.OSDescription;

    // NativeLibrary.Load("commented example") is not an invocation.
    public static nint MapVerifiedImage(string path) => LoadLibraryExW(path, 0, 0x900);

    [DllImport("kernel32.dll")]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
}
