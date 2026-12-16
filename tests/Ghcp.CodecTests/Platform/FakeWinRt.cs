using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

internal sealed class FakeWinRt : WinRtAbi
{
    private readonly ConcurrentDictionary<nint, Item> live = new();
    private readonly ConcurrentDictionary<nint, string> strings = new();
    private int next = 100;
    private int stringsCreated;
    private int stringsDeleted;
    private int providerStarts;
    private int accountStarts;
    private int tokenStarts;
    private int closes;
    private int cancels;

    internal int StringsCreated => Volatile.Read(ref stringsCreated);
    internal int StringsDeleted => Volatile.Read(ref stringsDeleted);
    internal int ProviderStarts => Volatile.Read(ref providerStarts);
    internal int AccountStarts => Volatile.Read(ref accountStarts);
    internal int TokenStarts => Volatile.Read(ref tokenStarts);
    internal int Closes => Volatile.Read(ref closes);
    internal int Cancels => Volatile.Read(ref cancels);
    internal int LiveCount => live.Count;
    internal int OutstandingStrings => strings.Count;
    internal int AfterRelease { get; private set; }
    internal int? ActivationError { get; set; }
    internal int? InteropError { get; set; }
    internal int? TokenStartError { get; set; }
    internal int? CompletionRegistrationError { get; set; }
    internal int TokenStatus { get; set; }
    internal int ProviderError { get; set; } = 0x123;
    internal int AsyncStatus { get; set; } = 1;
    internal int AsyncError { get; set; } = unchecked((int)0x81234567);
    internal bool NullProvider { get; set; }
    internal bool HoldProvider { get; set; }
    internal bool HoldToken { get; set; }
    internal string TokenText { get; set; } = "FAKE-WINRT-TOKEN";
    internal string Expiry { get; set; } = "13441883768";
    internal nint Window { get; set; } = 234;
    internal nint Foreground { get; } = 345;
    internal int ForegroundCalls { get; private set; }
    internal bool UsedAccountOverload { get; private set; }
    internal nint UsedWindow { get; private set; }
    internal string? UsedAccount { get; private set; }
    internal Action? CancelEntered { get; set; }
    internal Action? BorrowObserved { get; set; }
    internal Action? OperationAddRef { get; set; }
    internal ConcurrentQueue<Action<int>> Pending { get; } = new();
    internal Dictionary<string, string> RequestProperties { get; } = new(StringComparer.Ordinal);
    internal IReadOnlyList<Dictionary<string, string>> Accounts { get; set; } =
    [
        Account("one", "oid", "72f988bf-86f1-41af-91ab-2d7cd011db47"),
    ];

    internal static Dictionary<string, string> Account(string id, string oid, string tenant) => new(StringComparer.Ordinal)
    {
        ["id"] = id,
        ["HomeOID"] = oid,
        ["HomeTenantId"] = tenant,
        ["UPN"] = id + "@example.test",
        ["Authority"] = "https://login.example.test/path",
    };

    internal override nint CreateString(string value)
    {
        nint handle = Next();
        strings[handle] = value;
        Interlocked.Increment(ref stringsCreated);
        return handle;
    }

    internal override string ReadString(nint value) => value == 0 ? "" : strings[value];

    internal override void DeleteString(nint value)
    {
        if (value != 0)
        {
            if (!strings.TryRemove(value, out _))
            {
                throw new InvalidOperationException("HSTRING deleted twice.");
            }

            Interlocked.Increment(ref stringsDeleted);
        }
    }

    internal override nint Activate(nint className, Guid iid)
    {
        _ = ReadString(className);
        WinRtCallException.Check(ActivationError ?? 0);
        return New(iid == WinRtIds.RequestFactory ? Kind.RequestFactory : Kind.Factory);
    }

    internal override nint Query(nint instance, Guid iid)
    {
        Item item = Get(instance);
        if (iid == WinRtIds.Interop)
        {
            WinRtCallException.Check(InteropError ?? 0);
            return NewInterop();
        }

        if (iid == WinRtIds.AsyncInfo)
        {
            return New(Kind.Info, item);
        }

        if (iid == WinRtIds.WebAccount2)
        {
            return New(Kind.Account, item.Payload);
        }

        throw new InvalidOperationException("Unexpected interface query.");
    }

    internal override void AddRef(nint instance)
    {
        Item item = Get(instance);
        Interlocked.Increment(ref item.Count);
        if (item.Kind is Kind.ProviderOperation or Kind.TokenOperation)
        {
            OperationAddRef?.Invoke();
        }
    }

    internal override void Release(nint instance)
    {
        Item item = Get(instance);
        if (Interlocked.Decrement(ref item.Count) != 0)
        {
            return;
        }

        if (!live.TryRemove(instance, out _))
        {
            throw new InvalidOperationException("Object removed twice.");
        }

        if (item.Kind == Kind.Interop)
        {
            FreeInterop(instance);
        }
    }

    internal override nint Pointer(nint instance, int slot)
    {
        Item item = Get(instance);
        return (item.Kind, slot) switch
        {
            (Kind.ProviderOperation, WinRtIds.GetResults) => NullProvider ? 0 : New(Kind.Provider),
            (Kind.AccountOperation, WinRtIds.GetResults) => New(Kind.AccountResult),
            (Kind.TokenOperation, WinRtIds.GetResults) => New(Kind.TokenResult),
            (Kind.AccountResult, WinRtIds.Accounts) => New(Kind.AccountVector),
            (Kind.TokenResult, WinRtIds.TokenResponses) => New(Kind.TokenVector),
            (Kind.TokenResult, WinRtIds.TokenError) => New(Kind.ProviderError),
            (Kind.TokenResponse, WinRtIds.TokenValue) => CreateString(TokenText),
            (Kind.TokenResponse, WinRtIds.TokenProperties) => New(Kind.Map, new Dictionary<string, string> { ["TokenExpiresOn"] = Expiry }),
            (Kind.Account, WinRtIds.AccountProperties) => New(Kind.Map, item.Payload),
            (Kind.Request, WinRtIds.RequestProperties) => New(Kind.Map, RequestProperties),
            _ => throw new InvalidOperationException("Unexpected pointer-returning slot."),
        };
    }

    internal override int Integer(nint instance, int slot) => (Get(instance).Kind, slot) switch
    {
        (Kind.AccountResult, WinRtIds.AccountsStatus) => 0,
        (Kind.TokenResult, WinRtIds.TokenStatus) => TokenStatus,
        (Kind.AccountVector, WinRtIds.VectorSize) => Accounts.Count,
        (Kind.TokenVector, WinRtIds.VectorSize) => 1,
        (Kind.ProviderError, WinRtIds.ProviderErrorCode) => ProviderError,
        (Kind.Info, WinRtIds.AsyncError) => AsyncError,
        _ => throw new InvalidOperationException("Unexpected integer-returning slot."),
    };

    internal override nint TwoPointers(nint instance, int slot, nint first, nint second)
    {
        _ = Get(instance);
        switch (slot)
        {
            case WinRtIds.FindProvider:
                if (ReadString(first) != "https://login.microsoft.com" ||
                    ReadString(second) != "https://login.microsoftonline.com/72f988bf-86f1-41af-91ab-2d7cd011db47")
                {
                    throw new InvalidOperationException("Wrong provider parameters.");
                }

                Interlocked.Increment(ref providerStarts);
                return New(Kind.ProviderOperation);
            case WinRtIds.FindAccounts when Get(first).Kind == Kind.Provider:
                _ = ReadString(second);
                Interlocked.Increment(ref accountStarts);
                return New(Kind.AccountOperation);
            case WinRtIds.SilentWithAccount:
                return TokenOperation(first, second);
            default:
                throw new InvalidOperationException("Unexpected method slot.");
        }
    }

    internal override nint At(nint instance, int slot, uint index) => (Get(instance).Kind, slot) switch
    {
        (Kind.AccountVector, WinRtIds.VectorGetAt) => New(Kind.Account, Accounts[(int)index]),
        (Kind.TokenVector, WinRtIds.VectorGetAt) when index == 0 => New(Kind.TokenResponse),
        _ => throw new InvalidOperationException("Unexpected vector access."),
    };

    internal override nint Lookup(nint instance, nint key) =>
        ((Dictionary<string, string>)Get(instance).Payload!).TryGetValue(ReadString(key), out string? result) ? CreateString(result) : 0;

    internal override void Insert(nint instance, nint key, nint value) =>
        ((Dictionary<string, string>)Get(instance).Payload!)[ReadString(key)] = ReadString(value);

    internal override nint Request(nint factory, nint provider, nint scope, nint client)
    {
        _ = Get(factory);
        _ = Get(provider);
        if (ReadString(scope) != "api://42c8f7bd-c7a8-4ba9-bc1c-91edfb716247/.default" ||
            ReadString(client) != "0ec893e0-5785-4de6-99da-4ed124e5296c")
        {
            throw new InvalidOperationException("Wrong request parameters.");
        }

        RequestProperties.Clear();
        return New(Kind.Request);
    }

    private unsafe nint NewInterop()
    {
        var instance = (nint*)NativeMemory.AllocZeroed(10, (nuint)sizeof(nint));
        nint* slots = instance + 2;
        instance[0] = (nint)slots;
        instance[1] = GCHandle.ToIntPtr(GCHandle.Alloc(this));
        slots[6] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, Guid*, nint*, int>)&WindowRequest;
        slots[7] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, nint, Guid*, nint*, int>)&WindowAccountRequest;
        live[(nint)instance] = new Item(Kind.Interop, null);
        return (nint)instance;
    }

    private static unsafe void FreeInterop(nint instance)
    {
        GCHandle.FromIntPtr(((nint*)instance)[1]).Free();
        NativeMemory.Free((void*)instance);
    }

    protected override nint WindowSlot(nint instance, int slot, bool withAccount)
    {
        // Reject mismatched signatures before the function pointer is invoked.
        return (Get(instance).Kind, slot, withAccount) switch
        {
            (Kind.Interop, 6, false) or (Kind.Interop, 7, true) => base.WindowSlot(instance, slot, withAccount),
            _ => throw new InvalidOperationException($"Unexpected interactive vtable slot {slot}."),
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int WindowRequest(nint instance, nint window, nint request, Guid* iid, nint* result) =>
        StartInteractive(instance, window, request, 0, *iid, result);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int WindowAccountRequest(nint instance, nint window, nint request, nint account, Guid* iid, nint* result) =>
        StartInteractive(instance, window, request, account, *iid, result);

    private static unsafe int StartInteractive(nint instance, nint window, nint request, nint account, Guid iid, nint* result)
    {
        if (iid != new Guid("0a815852-7c44-5674-b3d2-fa2e4c1e46c9"))
        {
            return unchecked((int)0x80004002);
        }

        var fake = (FakeWinRt)GCHandle.FromIntPtr(((nint*)instance)[1]).Target!;
        fake.UsedWindow = window;
        fake.UsedAccountOverload = account != 0;
        try
        {
            *result = fake.TokenOperation(request, account);
            return 0;
        }
        catch (WinRtCallException error)
        {
            return error.Code;
        }
        catch (Exception)
        {
            return unchecked((int)0x80004005);
        }
    }

    internal override nint ConsoleWindow() => Window;

    internal override nint ForegroundWindow()
    {
        ForegroundCalls++;
        return Foreground;
    }

    internal override void SetCompleted(nint operation, Guid handlerIid, Action<int> complete)
    {
        Item item = Get(operation);
        if (item.Kind == Kind.TokenOperation)
        {
            WinRtCallException.Check(CompletionRegistrationError ?? 0);
        }

        if ((item.Kind == Kind.ProviderOperation && handlerIid != WinRtIds.ProviderCompleted)
            || (item.Kind == Kind.AccountOperation && handlerIid != WinRtIds.AccountsCompleted)
            || (item.Kind == Kind.TokenOperation && handlerIid != WinRtIds.TokenCompleted))
        {
            throw new InvalidOperationException("Wrong completion handler IID.");
        }

        if ((item.Kind == Kind.ProviderOperation && HoldProvider) || (item.Kind == Kind.TokenOperation && HoldToken))
        {
            Pending.Enqueue(complete);
            return;
        }

        complete(item.Kind == Kind.TokenOperation ? AsyncStatus : 1);
    }

    internal override void Cancel(nint info)
    {
        _ = Get(info);
        Interlocked.Increment(ref cancels);
        CancelEntered?.Invoke();
        _ = Get(info);
    }

    internal override void BeforeCancelBorrow() => BorrowObserved?.Invoke();

    internal override void Close(nint info)
    {
        _ = Get(info);
        Interlocked.Increment(ref closes);
    }

    private nint TokenOperation(nint request, nint account)
    {
        _ = Get(request);
        UsedAccount = account == 0 ? null : ((Dictionary<string, string>)Get(account).Payload!)["id"];
        Interlocked.Increment(ref tokenStarts);
        WinRtCallException.Check(TokenStartError ?? 0);
        return New(Kind.TokenOperation);
    }

    private nint Next() => Interlocked.Increment(ref next);

    private nint New(Kind kind, object? value = null)
    {
        nint pointer = Next();
        live[pointer] = new Item(kind, value);
        return pointer;
    }

    private Item Get(nint pointer)
    {
        if (live.TryGetValue(pointer, out Item? item))
        {
            return item;
        }

        AfterRelease++;
        throw new InvalidOperationException("ABI call received a released object.");
    }

    private sealed class Item(Kind kind, object? payload)
    {
        internal Kind Kind { get; } = kind;
        internal object? Payload { get; } = payload;
        internal int Count = 1;
    }

    private enum Kind
    {
        Factory, RequestFactory, Interop, Info, ProviderOperation, AccountOperation, TokenOperation,
        Provider, Account, AccountResult, AccountVector, TokenResult, TokenVector, TokenResponse,
        Map, Request, ProviderError,
    }
}
