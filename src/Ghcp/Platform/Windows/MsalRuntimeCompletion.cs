using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

internal static unsafe class MsalRuntimeCompletion
{
    [ThreadStatic]
    private static int callbackDepth;

    internal interface ITarget
    {
        void OnComplete(nint result);

        void OnCallbackReturned();
    }

    internal static nint CallbackPointer => (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnComplete;

    internal static bool InCallback => callbackDepth > 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnComplete(nint result, nint cookie)
    {
        if (cookie == 0)
        {
            return;
        }

        var handle = GCHandle.FromIntPtr(cookie);
        if (handle.Target is ITarget target)
        {
            callbackDepth++;
            try
            {
                try
                {
                    target.OnComplete(result);
                }
                finally
                {
                    target.OnCallbackReturned();
                }
            }
            finally
            {
                callbackDepth--;
            }
        }
    }
}
