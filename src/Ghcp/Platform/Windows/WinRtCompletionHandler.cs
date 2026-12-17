using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

internal static unsafe class WinRtCompletionHandler
{
    private static readonly Guid Unknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid Agile = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    private static readonly nint Vtable = CreateVtable();

    internal static nint Create(Guid iid, Action<int> complete)
    {
        var instance = (Instance*)NativeMemory.Alloc((nuint)sizeof(Instance));
        instance->Vtable = Vtable;
        instance->Handler = GCHandle.ToIntPtr(GCHandle.Alloc(complete));
        instance->Iid = iid;
        instance->Count = 1;
        return (nint)instance;
    }

    private static nint CreateVtable()
    {
        var slots = (nint*)NativeMemory.Alloc(4, (nuint)sizeof(nint));
        slots[0] = (nint)(delegate* unmanaged[Stdcall]<Instance*, Guid*, nint*, int>)&Query;
        slots[1] = (nint)(delegate* unmanaged[Stdcall]<Instance*, uint>)&AddRef;
        slots[2] = (nint)(delegate* unmanaged[Stdcall]<Instance*, uint>)&Release;
        slots[3] = (nint)(delegate* unmanaged[Stdcall]<Instance*, nint, int, int>)&Invoke;
        return (nint)slots;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(Instance* instance, Guid* iid, nint* result)
    {
        if (*iid == Unknown || *iid == Agile || *iid == instance->Iid)
        {
            *result = (nint)instance;
            Interlocked.Increment(ref instance->Count);
            return 0;
        }

        *result = 0;
        return unchecked((int)0x80004002);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Instance* instance) => (uint)Interlocked.Increment(ref instance->Count);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Instance* instance)
    {
        int count = Interlocked.Decrement(ref instance->Count);
        if (count == 0)
        {
            GCHandle.FromIntPtr(instance->Handler).Free();
            NativeMemory.Free(instance);
        }

        return (uint)count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Invoke(Instance* instance, nint operation, int status)
    {
        try
        {
            ((Action<int>)GCHandle.FromIntPtr(instance->Handler).Target!)(status);
            return 0;
        }
        catch (Exception)
        {
            return unchecked((int)0x80004005);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Instance
    {
        internal nint Vtable;
        internal nint Handler;
        internal Guid Iid;
        internal int Count;
    }
}
