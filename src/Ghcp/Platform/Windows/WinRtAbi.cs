namespace Ghcp.Platform.Windows;

internal abstract class WinRtAbi
{
    internal abstract nint CreateString(string value);
    internal abstract string ReadString(nint value);
    internal abstract void DeleteString(nint value);
    internal abstract nint Activate(nint className, Guid iid);
    internal abstract nint Query(nint instance, Guid iid);
    internal abstract void AddRef(nint instance);
    internal abstract void Release(nint instance);
    internal abstract nint Pointer(nint instance, int slot);
    internal abstract int Integer(nint instance, int slot);
    internal abstract nint TwoPointers(nint instance, int slot, nint first, nint second);
    internal abstract nint At(nint instance, int slot, uint index);
    internal abstract nint Lookup(nint instance, nint key);
    internal abstract void Insert(nint instance, nint key, nint value);
    internal abstract nint Request(nint factory, nint provider, nint scope, nint client);
    protected static unsafe nint Slot(nint instance, int slot) =>
        instance != 0 ? (*(nint**)instance)[slot] : throw new WinRtCallException(unchecked((int)0x80004003));

    protected virtual nint WindowSlot(nint instance, int slot, bool withAccount) => Slot(instance, slot);

    internal unsafe nint RequestForWindow(nint interop, nint window, nint request)
    {
        Guid iid = WinRtIds.TokenOperation;
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, Guid*, nint*, int>)WindowSlot(interop, WinRtIds.RequestForWindow, withAccount: false))(
            interop, window, request, &iid, &value));
        return value;
    }

    internal unsafe nint RequestWithAccountForWindow(nint interop, nint window, nint request, nint account)
    {
        Guid iid = WinRtIds.TokenOperation;
        nint value = 0;
        WinRtCallException.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, Guid*, nint*, int>)WindowSlot(interop, WinRtIds.RequestWithAccountForWindow, withAccount: true))(
            interop, window, request, account, &iid, &value));
        return value;
    }

    internal abstract nint ConsoleWindow();
    internal abstract nint ForegroundWindow();
    internal abstract void SetCompleted(nint operation, Guid handlerIid, Action<int> complete);
    internal virtual void BeforeCancelBorrow() { }
    internal abstract void Cancel(nint info);
    internal abstract void Close(nint info);
}
