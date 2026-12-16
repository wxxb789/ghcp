using System;

namespace Ghcp.ScannerCases.Partial;

public partial class Widget
{
    public static void Log(Action<string> sink, string message)
    {
        sink(message);
    }
}
