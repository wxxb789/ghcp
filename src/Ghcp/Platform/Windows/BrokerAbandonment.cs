namespace Ghcp.Platform.Windows;

internal sealed class BrokerAbandonment
{
    private int outstanding;
    private int disabled;

    internal bool Disabled => Volatile.Read(ref disabled) != 0;
    internal int Outstanding => Volatile.Read(ref outstanding);
    internal void Started()
    {
        if (Interlocked.Increment(ref outstanding) >= 4)
        {
            Volatile.Write(ref disabled, 1);
        }
    }

    internal void Ended() => Interlocked.Decrement(ref outstanding);
}
