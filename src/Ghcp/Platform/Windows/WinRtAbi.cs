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
    internal abstract nint RequestForWindow(nint interop, nint window, nint request);
    internal abstract nint RequestWithAccountForWindow(nint interop, nint window, nint request, nint account);
    internal abstract nint ConsoleWindow();
    internal abstract nint ForegroundWindow();
    internal abstract void SetCompleted(nint operation, Guid handlerIid, Action<int> complete);
    internal virtual void BeforeCancelBorrow() { }
    internal abstract void Cancel(nint info);
    internal abstract void Close(nint info);
}
