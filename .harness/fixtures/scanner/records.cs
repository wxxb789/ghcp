namespace Ghcp.ScannerCases.Records;

public sealed record Money(decimal Amount, string Currency);

public readonly record struct Point(int X, int Y);

public record class Person(string Name);

public record Pair<TFirst, TSecond>(TFirst First, TSecond Second);
