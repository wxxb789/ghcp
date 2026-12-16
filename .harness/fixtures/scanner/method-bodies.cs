using System;
using System.Collections.Generic;

namespace Ghcp.ScannerCases.Bodies;

public sealed class Calculator
{
    public int Sum(int left, int right) => left + right;

    public Func<int, int> Doubler()
    {
        static int Double(int value) => value * 2;

        return Double;
    }

    public object Anonymous() => new { Name = "x", Value = 1 };

    public (int, string) Tuple() => (1, "one");

    public IReadOnlyList<object> Items()
    {
        return new List<object> { default(int), default(string)! };
    }
}
