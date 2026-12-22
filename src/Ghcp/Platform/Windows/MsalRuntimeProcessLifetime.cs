using System.Runtime.CompilerServices;

namespace Ghcp.Platform.Windows;

/// <summary>
/// Tracks operation and callback lifetime for one native MSALRuntime module. Production shares
/// <see cref="MsalRuntimeNative.Instance"/>, so every broker in the process shares one gate.
/// </summary>
internal sealed class MsalRuntimeProcessLifetime
{
    private static readonly ConditionalWeakTable<MsalRuntimeAbi, MsalRuntimeProcessLifetime> Instances = new();
    private readonly object sync = new();
    private int activeOperations;
    private int callbackObserved;
    private bool shutdownDone;

    internal static MsalRuntimeProcessLifetime For(MsalRuntimeAbi abi) =>
        Instances.GetValue(abi, static _ => new MsalRuntimeProcessLifetime());

    internal void EnterOperation()
    {
        lock (sync)
        {
            activeOperations++;
        }
    }

    internal void LeaveOperation()
    {
        lock (sync)
        {
            activeOperations--;
        }
    }

    internal void ObserveCallback() => Interlocked.Exchange(ref callbackObserved, 1);

    internal bool TryCompleteShutdown(out bool callNative)
    {
        lock (sync)
        {
            callNative = false;
            if (activeOperations != 0)
            {
                return false;
            }

            if (shutdownDone)
            {
                return true;
            }

            shutdownDone = true;
            callNative = Volatile.Read(ref callbackObserved) == 0 && !MsalRuntimeCompletion.InCallback;
            return true;
        }
    }
}
