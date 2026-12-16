using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WinRtNative : WinRtAbi
{
    internal static WinRtNative Instance { get; } = new();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint className, Guid* iid, nint* result);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* source, uint length, nint* result);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll")]
    private static partial char* WindowsGetStringRawBuffer(nint value, uint* length);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint value);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetConsoleWindow();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    private static nint Slot(nint instance, int slot) =>
        instance != 0 ? (*(nint**)instance)[slot] : throw new WinRtCallException(unchecked((int)0x80004003));

    internal override nint CreateString(string value)
    {
        nint handle = 0;
        fixed (char* characters = value)
        {
            WinRtCallException.Check(WindowsCreateString(characters, (uint)value.Length, &handle));
        }

        return handle;
    }

    internal override string ReadString(nint value)
    {
        uint length = 0;
        char* data = WindowsGetStringRawBuffer(value, &length);
        return new string(data, 0, checked((int)length));
    }

    internal override void DeleteString(nint value)
    {
        if (value != 0)
        {
            _ = WindowsDeleteString(value);
        }
    }

    internal override nint Activate(nint className, Guid iid)
    {
        nint value = 0;
        WinRtCallException.Check(RoGetActivationFactory(className, &iid, &value));
        return value;
    }

    internal override nint Query(nint instance, Guid iid)
    {
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, &iid, &value));
        return value;
    }

    internal override void AddRef(nint instance) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 1))(instance);

    internal override void Release(nint instance) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);

    internal override nint Pointer(nint instance, int slot)
    {
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot))(instance, &value));
        return value;
    }

    internal override int Integer(nint instance, int slot)
    {
        int value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(instance, slot))(instance, &value));
        return value;
    }

    internal override nint TwoPointers(nint instance, int slot, nint first, nint second)
    {
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(instance, slot))(
            instance, first, second, &value));
        return value;
    }

    internal override nint At(nint instance, int slot, uint index)
    {
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(instance, slot))(
            instance, index, &value));
        return value;
    }

    internal override nint Lookup(nint instance, nint key)
    {
        const int bounds = unchecked((int)0x8000000B);
        nint value = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(instance, WinRtIds.MapLookup))(instance, key, &value);
        if (hr == bounds)
        {
            return 0;
        }

        WinRtCallException.Check(hr);
        return value;
    }

    internal override void Insert(nint instance, nint key, nint value)
    {
        byte replaced = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, byte*, int>)Slot(instance, WinRtIds.MapInsert))(
            instance, key, value, &replaced));
    }

    internal override nint Request(nint factory, nint provider, nint scope, nint client)
    {
        nint value = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint*, int>)Slot(factory, WinRtIds.CreateRequest))(
            factory, provider, scope, client, &value);
        WinRtCallException.Check(hr);
        return value;
    }

    internal override nint RequestForWindow(nint interop, nint window, nint request)
    {
        Guid iid = WinRtIds.TokenOperation;
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, Guid*, nint*, int>)Slot(interop, WinRtIds.RequestForWindow))(
            interop, window, request, &iid, &value));
        return value;
    }

    internal override nint RequestWithAccountForWindow(nint interop, nint window, nint request, nint account)
    {
        Guid iid = WinRtIds.TokenOperation;
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, Guid*, nint*, int>)Slot(interop, WinRtIds.RequestWithAccountForWindow))(
            interop, window, request, account, &iid, &value));
        return value;
    }

    internal override nint ConsoleWindow() => GetConsoleWindow();

    internal override nint ForegroundWindow() => GetForegroundWindow();

    internal override void SetCompleted(nint operation, Guid handlerIid, Action<int> complete)
    {
        nint handler = WinRtCompletionHandler.Create(handlerIid, complete);
        try
        {
            WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(operation, WinRtIds.PutCompleted))(
                operation, handler));
        }
        finally
        {
            Release(handler);
        }
    }

    internal override void Cancel(nint info) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, WinRtIds.AsyncCancel))(info);

    internal override void Close(nint info) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, WinRtIds.AsyncClose))(info);
}
