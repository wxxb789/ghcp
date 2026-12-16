namespace Ghcp.ScannerCases.Nested;

public class Outer
{
    public delegate void Callback(int value);

    public class Inner
    {
        public enum Mode
        {
            Off,
            On,
        }

        public record Snapshot(Mode Current);
    }

    public struct Cell
    {
        public int Value;
    }
}
