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
    private readonly object startupSync = new();
    private int activeOperations;
    private int liveBrokers;
    private int callbackObserved;
    private bool startedNative;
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

    /// <summary>
    /// Starts the native runtime once per process lifetime and registers the calling broker as live.
    /// Returns the native startup error handle, or 0 when the runtime is already started or starts cleanly.
    /// </summary>
    internal nint EnsureStarted(Func<nint> start)
    {
        lock (startupSync)
        {
            lock (sync)
            {
                if (startedNative)
                {
                    liveBrokers++;
                    return 0;
                }
            }

            // Never hold the gate across the native call: a stalled Startup must not block
            // ReleaseBroker or TryCompleteShutdown, so CLI exit can always complete.
            nint error = start();
            lock (sync)
            {
                if (error != 0)
                {
                    return error;
                }

                startedNative = true;
                liveBrokers++;
                return 0;
            }
        }
    }

    internal void ReleaseBroker()
    {
        lock (sync)
        {
            if (liveBrokers > 0)
            {
                liveBrokers--;
            }
        }
    }

    internal void ObserveCallback() => Interlocked.Exchange(ref callbackObserved, 1);

    internal bool TryCompleteShutdown(Action shutdown)
    {
        lock (sync)
        {
            if (liveBrokers != 0 || activeOperations != 0)
            {
                return false;
            }

            if (!startedNative || shutdownDone)
            {
                return true;
            }

            if (Volatile.Read(ref callbackObserved) == 0 && !MsalRuntimeCompletion.InCallback)
            {
                try
                {
                    shutdown();
                }
                catch (Exception)
                {
                }
                finally
                {
                    startedNative = false;
                    shutdownDone = false;
                }
            }
            else
            {
                shutdownDone = true;
            }

            return true;
        }
    }
}
