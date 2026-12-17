using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

internal sealed class FakeMsalRuntimeAbi : MsalRuntimeAbi
{
    internal enum StartKind
    {
        DiscoverAccounts,
        SignInSilently,
        AcquireTokenSilently,
        SignInInteractively,
        AcquireTokenInteractively,
    }

    internal sealed class StartScript
    {
        internal bool Hold { get; set; }
        internal bool InlineOnError { get; set; }
        internal bool AsyncHandleZero { get; set; }
        internal int? ErrorStatus { get; set; }
        internal long ErrorCode { get; set; }
        internal int ErrorTag { get; set; } = 0x1234;
        internal int? ResultStatus { get; set; }
        internal long ResultCode { get; set; }
        internal int ResultTag { get; set; } = 0x5678;
        internal string? TokenText { get; set; }
        internal IReadOnlyList<TestAccount>? Accounts { get; set; }
        internal ManualResetEventSlim? Entered { get; set; }
        internal ManualResetEventSlim? Release { get; set; }
        internal Action? OnCancel { get; set; }
    }

    internal sealed record TestAccount(string HomeAccountId, string UserName, string Environment);

    internal sealed class ErrorInfo(string context, int status, long code, int tag)
    {
        internal string Context { get; } = context;
        internal int Status { get; } = status;
        internal long Code { get; } = code;
        internal int Tag { get; } = tag;
    }

    private sealed class PendingStart(
        StartKind kind, nint callback, nint callbackData, nint asyncHandle, StartScript script)
    {
        internal StartKind Kind { get; } = kind;
        internal nint Callback { get; } = callback;
        internal nint CallbackData { get; } = callbackData;
        internal nint AsyncHandle { get; } = asyncHandle;
        internal StartScript Script { get; } = script;
    }

    private sealed class AuthResult
    {
        internal string Token = "";
        internal long ExpiresOn;
        internal bool HasError;
        internal ErrorInfo? Error;
    }

    private sealed class DiscoverResult
    {
        internal IReadOnlyList<TestAccount> Accounts = [];
        internal bool HasError;
        internal ErrorInfo? Error;
    }

    private readonly object sync = new();
    private long nextHandle = 0x10000;
    private readonly Dictionary<nint, ErrorInfo> errors = new();
    private readonly HashSet<nint> asyncHandles = [];
    private readonly HashSet<nint> parameters = [];
    private readonly HashSet<nint> accounts = [];
    private readonly HashSet<nint> authResults = [];
    private readonly Dictionary<nint, AuthResult> authResultState = new();
    private readonly Dictionary<nint, DiscoverResult> discoverResultState = new();
    private readonly HashSet<nint> discoverResults = [];
    private readonly List<PendingStart> pending = [];
    private readonly List<StartKind> starts = [];
    private int errorReleases;
    private int doubleReleases;
    private int releaseAsyncHandleCalls;
    private int releaseAuthResultCalls;
    private int releaseAccountCalls;
    private int releaseAuthParametersCalls;
    private int releaseDiscoverResultCalls;
    private int cancelCalls;
    private int cancelZeroCalls;
    private int getStatusCalls;
    private int getErrorCodeCalls;
    private int getTagCalls;
    private int getContextCalls;
    private int startupCalls;
    private int shutdownCalls;
    private int piiCalls;
    private int lastPiiEnabled;
    private int setScopesCalls;
    private int setRedirectCalls;
    private int createParametersCalls;
    private int releasedCancelErrors;
    private readonly Dictionary<StartKind, StartScript> scripts = new()
    {
        [StartKind.DiscoverAccounts] = new StartScript(),
        [StartKind.SignInSilently] = new StartScript(),
        [StartKind.AcquireTokenSilently] = new StartScript(),
        [StartKind.SignInInteractively] = new StartScript(),
        [StartKind.AcquireTokenInteractively] = new StartScript(),
    };

    internal StartScript Script(StartKind kind) => scripts[kind];
    internal string TokenText { get; set; } = "FAKE-TOKEN";
    internal long ExpiresOn { get; set; } = 1797412474;
    internal string Context { get; set; } = "fake context";
    internal IReadOnlyList<TestAccount> Accounts { get; set; } =
    [
        new("oid.tenant", "fake@example.test", "login.microsoftonline.com"),
    ];
    internal int? StartupErrorStatus { get; set; }
    internal int? CreateParametersErrorStatus { get; set; }
    internal int? ScopeErrorStatus { get; set; }
    internal int? RedirectErrorStatus { get; set; }
    internal int? CancelReturnErrorStatus { get; set; }
    internal Action? CancelEntered { get; set; }
    internal Action? CancelRelease { get; set; }
    internal Action? PendingAdded { get; set; }
    internal HashSet<string> MissingExports { get; } = new(StringComparer.Ordinal);
    internal int? ReleaseAsyncHandleErrorStatus { get; set; }
    internal int? ReleaseAuthResultErrorStatus { get; set; }
    internal int? ReleaseAccountErrorStatus { get; set; }
    internal int? ReleaseAuthParametersErrorStatus { get; set; }
    internal int? ReleaseDiscoverResultErrorStatus { get; set; }
    internal int? ReleaseErrorFailure { get; set; }
    internal int LastPiiEnabled => Volatile.Read(ref lastPiiEnabled);
    internal int StartupCalls => Volatile.Read(ref startupCalls);
    internal int ShutdownCalls => Volatile.Read(ref shutdownCalls);
    internal int SetScopesCalls => Volatile.Read(ref setScopesCalls);
    internal int GetContextCalls => Volatile.Read(ref getContextCalls);
    internal int GetStatusCalls => Volatile.Read(ref getStatusCalls);
    internal int GetErrorCodeCalls => Volatile.Read(ref getErrorCodeCalls);
    internal int GetTagCalls => Volatile.Read(ref getTagCalls);
    internal int CancelCalls => Volatile.Read(ref cancelCalls);
    internal int CancelZeroCalls => Volatile.Read(ref cancelZeroCalls);
    internal int ReleaseAsyncHandleCalls => Volatile.Read(ref releaseAsyncHandleCalls);
    internal int ReleaseAuthResultCalls => Volatile.Read(ref releaseAuthResultCalls);
    internal int ReleaseAccountCalls => Volatile.Read(ref releaseAccountCalls);
    internal int ReleaseAuthParametersCalls => Volatile.Read(ref releaseAuthParametersCalls);
    internal int ReleaseDiscoverResultCalls => Volatile.Read(ref releaseDiscoverResultCalls);
    internal int ErrorReleaseCalls => Volatile.Read(ref errorReleases);
    internal int DoubleReleases => Volatile.Read(ref doubleReleases);
    internal int LiveErrors
    {
        get
        {
            lock (sync)
            {
                return errors.Count;
            }
        }
    }

    internal int LiveAsyncHandles
    {
        get
        {
            lock (sync)
            {
                return asyncHandles.Count;
            }
        }
    }

    internal int LiveAccounts
    {
        get
        {
            lock (sync)
            {
                return accounts.Count;
            }
        }
    }

    internal int LiveResults
    {
        get
        {
            lock (sync)
            {
                return authResults.Count + discoverResults.Count;
            }
        }
    }

    internal int PendingCount(StartKind kind)
    {
        lock (sync)
        {
            return pending.Count(item => item.Kind == kind);
        }
    }

    internal int PendingTotal
    {
        get
        {
            lock (sync)
            {
                return pending.Count;
            }
        }
    }

    internal IReadOnlyList<nint> LiveAccountHandles()
    {
        lock (sync)
        {
            return accounts.ToArray();
        }
    }

    internal nint CompletePending(
        StartKind kind,
        int? resultStatus = null,
        string? tokenText = null,
        IReadOnlyList<TestAccount>? accounts = null)
    {
        PendingStart item;
        lock (sync)
        {
            int index = pending.FindIndex(entry => entry.Kind == kind);
            if (index < 0)
            {
                throw new InvalidOperationException($"No pending {kind} start.");
            }

            item = pending[index];
            pending.RemoveAt(index);
        }

        nint result = kind == StartKind.DiscoverAccounts
            ? CreateDiscoverResult(item.Script, resultStatus ?? item.Script.ResultStatus, accounts ?? item.Script.Accounts)
            : CreateAuthResult(item.Script, resultStatus ?? item.Script.ResultStatus, tokenText ?? item.Script.TokenText);
        Invoke(item.Callback, item.CallbackData, result);
        return result;
    }

    internal static unsafe void InvokeCallbackDirect(nint callback, nint callbackData, nint result)
    {
        if (callback == 0)
        {
            throw new InvalidOperationException("No callback.");
        }

        ((delegate* unmanaged[Cdecl]<nint, nint, void>)callback)(result, callbackData);
    }

    private static void Invoke(nint callback, nint callbackData, nint result)
    {
        if (callback == 0)
        {
            throw new InvalidOperationException("No callback.");
        }

        InvokeDirect(callback, callbackData, result);
    }

    private static unsafe void InvokeDirect(nint callback, nint callbackData, nint result) =>
        ((delegate* unmanaged[Cdecl]<nint, nint, void>)callback)(result, callbackData);

    internal nint PendingCookie(StartKind kind)
    {
        lock (sync)
        {
            return pending.First(item => item.Kind == kind).CallbackData;
        }
    }

    internal nint PendingHandle(StartKind kind)
    {
        lock (sync)
        {
            return pending.First(item => item.Kind == kind).AsyncHandle;
        }
    }

    internal nint PendingCallback(StartKind kind)
    {
        lock (sync)
        {
            return pending.First(item => item.Kind == kind).Callback;
        }
    }

    private nint NextHandle()
    {
        lock (sync)
        {
            return (nint)(++nextHandle);
        }
    }

    private nint NewError(int status, long code, int tag, string context)
    {
        nint handle = NextHandle();
        lock (sync)
        {
            errors[handle] = new ErrorInfo(context, status, code, tag);
        }

        return handle;
    }

    private nint ErrorOrSuccess(int? status, long code, int tag, string context)
    {
        if (status is null)
        {
            return 0;
        }

        return NewError(status.Value, code, tag, context);
    }

    private nint CreateAuthResult(StartScript script, int? status, string? tokenText)
    {
        nint handle = NextHandle();
        lock (sync)
        {
            authResults.Add(handle);
            var state = new AuthResult
            {
                Token = tokenText ?? TokenText,
                ExpiresOn = ExpiresOn,
            };
            if (status is int failure)
            {
                state.HasError = true;
                state.Error = new ErrorInfo(Context, failure, script.ResultCode, script.ResultTag);
            }

            authResultState[handle] = state;
        }

        return handle;
    }

    private nint CreateDiscoverResult(StartScript script, int? status, IReadOnlyList<TestAccount>? accounts)
    {
        nint handle = NextHandle();
        lock (sync)
        {
            discoverResults.Add(handle);
            IReadOnlyList<TestAccount> configured = accounts ?? Accounts;
            var state = new DiscoverResult
            {
                Accounts = configured,
            };
            if (status is int failure)
            {
                state.HasError = true;
                state.Error = new ErrorInfo(Context, failure, script.ResultCode, script.ResultTag);
            }

            discoverResultState[handle] = state;
        }

        return handle;
    }

    private nint Start(
        StartKind kind,
        nint callback,
        nint callbackData,
        out nint asyncHandle)
    {
        StartScript script = scripts[kind];
        lock (sync)
        {
            starts.Add(kind);
        }

        script.Entered?.Set();
        script.Release?.Wait();
        nint handle = script.AsyncHandleZero ? 0 : NextHandle();
        if (handle != 0)
        {
            lock (sync)
            {
                asyncHandles.Add(handle);
            }
        }

        asyncHandle = handle;
        lock (sync)
        {
            pending.Add(new PendingStart(kind, callback, callbackData, handle, script));
        }

        PendingAdded?.Invoke();
        if (script.ErrorStatus is int errorStatus)
        {
            if (script.InlineOnError)
            {
                nint inlineResult = kind == StartKind.DiscoverAccounts
                    ? CreateDiscoverResult(script, script.ResultStatus, script.Accounts)
                    : CreateAuthResult(script, script.ResultStatus, script.TokenText);
                Invoke(callback, callbackData, inlineResult);
                RemovePending(kind, callbackData);
            }
            else if (!script.Hold)
            {
                RemovePending(kind, callbackData);
            }

            return NewError(errorStatus, script.ErrorCode, script.ErrorTag, Context);
        }

        if (!script.Hold)
        {
            PendingStart item = RemovePending(kind, callbackData);
            nint result = kind == StartKind.DiscoverAccounts
                ? CreateDiscoverResult(item.Script, item.Script.ResultStatus, item.Script.Accounts)
                : CreateAuthResult(item.Script, item.Script.ResultStatus, item.Script.TokenText);
            Invoke(callback, callbackData, result);
        }

        return 0;
    }

    private PendingStart RemovePending(StartKind kind, nint callbackData)
    {
        lock (sync)
        {
            int index = pending.FindIndex(item => item.Kind == kind && item.CallbackData == callbackData);
            if (index < 0)
            {
                return new PendingStart(kind, 0, callbackData, 0, scripts[kind]);
            }

            PendingStart item = pending[index];
            pending.RemoveAt(index);
            return item;
        }
    }

    internal override nint Startup()
    {
        Interlocked.Increment(ref startupCalls);
        return StartupErrorStatus is int status ? NewError(status, 0, 0, Context) : 0;
    }

    internal override void Shutdown() => Interlocked.Increment(ref shutdownCalls);

    internal override void SetIsPiiEnabled(int enabled)
    {
        Interlocked.Increment(ref piiCalls);
        Volatile.Write(ref lastPiiEnabled, enabled);
    }

    internal override nint CreateAuthParameters(string clientId, string authority, out nint authParameters)
    {
        Interlocked.Increment(ref createParametersCalls);
        if (CreateParametersErrorStatus is int status)
        {
            authParameters = 0;
            return NewError(status, 0, 0, Context);
        }

        authParameters = NextHandle();
        lock (sync)
        {
            parameters.Add(authParameters);
        }

        return 0;
    }

    internal override nint SetRequestedScopes(nint authParameters, string scopes)
    {
        Interlocked.Increment(ref setScopesCalls);
        if (authParameters == 0)
        {
            return NewError(6, 0, 0, Context);
        }

        return ErrorOrSuccess(ScopeErrorStatus, 0, 0, Context);
    }

    internal override nint SetRedirectUri(nint authParameters, string redirectUri)
    {
        Interlocked.Increment(ref setRedirectCalls);
        return ErrorOrSuccess(RedirectErrorStatus, 0, 0, Context);
    }

    internal override nint ReleaseAuthParameters(nint authParameters)
    {
        Interlocked.Increment(ref releaseAuthParametersCalls);
        if (!Remove(parameters, authParameters))
        {
            Interlocked.Increment(ref doubleReleases);
            return 0;
        }

        return ErrorOrSuccess(ReleaseAuthParametersErrorStatus, 0, 0, Context);
    }

    internal override nint DiscoverAccountsAsync(
        string? clientId, string? correlationId, nint callback, nint callbackData, out nint asyncHandle) =>
        Start(StartKind.DiscoverAccounts, callback, callbackData, out asyncHandle);

    internal override nint GetDiscoverAccountsAt(nint result, int index, out nint account)
    {
        DiscoverResult state;
        lock (sync)
        {
            if (!discoverResultState.TryGetValue(result, out DiscoverResult? found))
            {
                account = 0;
                return NewError(6, 0, 0, Context);
            }

            state = found;
        }

        if (state.HasError || index < 0 || index >= state.Accounts.Count)
        {
            account = 0;
            return 0;
        }

        account = NextHandle();
        lock (sync)
        {
            accounts.Add(account);
            accountValues[account] = state.Accounts[index];
        }

        return 0;
    }

    private readonly Dictionary<nint, TestAccount> accountValues = new();

    internal override nint GetDiscoverAccountsError(nint result, out nint error)
    {
        DiscoverResult state;
        lock (sync)
        {
            if (!discoverResultState.TryGetValue(result, out DiscoverResult? found))
            {
                state = new DiscoverResult();
            }
            else
            {
                state = found;
            }
        }

        if (state.HasError)
        {
            error = NewError(state.Error!.Status, state.Error.Code, state.Error.Tag, state.Error.Context);
        }
        else
        {
            error = 0;
        }

        return 0;
    }

    internal override nint ReleaseDiscoverAccountsResult(nint result)
    {
        Interlocked.Increment(ref releaseDiscoverResultCalls);
        lock (sync)
        {
            if (!discoverResults.Remove(result))
            {
                Interlocked.Increment(ref doubleReleases);
                return 0;
            }

            discoverResultState.Remove(result);
        }

        return ErrorOrSuccess(ReleaseDiscoverResultErrorStatus, 0, 0, Context);
    }

    internal override nint SignInSilentlyAsync(
        nint authParameters, string? correlationId, nint callback, nint callbackData, out nint asyncHandle) =>
        Start(StartKind.SignInSilently, callback, callbackData, out asyncHandle);

    internal override nint AcquireTokenSilentlyAsync(
        nint authParameters, string? correlationId, nint account, nint callback, nint callbackData, out nint asyncHandle)
    {
        lastSilentAccount = account;
        return Start(StartKind.AcquireTokenSilently, callback, callbackData, out asyncHandle);
    }

    internal override nint SignInInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, string? accountHint, nint callback, nint callbackData,
        out nint asyncHandle)
    {
        lastHint = accountHint;
        lastWindow = parentHwnd;
        return Start(StartKind.SignInInteractively, callback, callbackData, out asyncHandle);
    }

    internal override nint AcquireTokenInteractivelyAsync(
        nint parentHwnd, nint authParameters, string? correlationId, nint account, nint callback, nint callbackData,
        out nint asyncHandle)
    {
        lastInteractiveAccount = account;
        lastWindow = parentHwnd;
        return Start(StartKind.AcquireTokenInteractively, callback, callbackData, out asyncHandle);
    }

    private nint lastSilentAccount;
    private nint lastInteractiveAccount;
    private nint lastWindow;
    private string? lastHint;
    internal nint LastSilentAccount => Volatile.Read(ref lastSilentAccount);
    internal nint LastInteractiveAccount => Volatile.Read(ref lastInteractiveAccount);
    internal nint LastWindow => Volatile.Read(ref lastWindow);
    internal string? LastHint => lastHint;

    internal override nint ReleaseAsyncHandle(nint asyncHandle)
    {
        Interlocked.Increment(ref releaseAsyncHandleCalls);
        if (!Remove(asyncHandles, asyncHandle))
        {
            Interlocked.Increment(ref doubleReleases);
            return 0;
        }

        return ErrorOrSuccess(ReleaseAsyncHandleErrorStatus, 0, 0, Context);
    }

    internal override nint CancelAsyncOperation(nint asyncHandle)
    {
        Interlocked.Increment(ref cancelCalls);
        if (asyncHandle == 0)
        {
            Interlocked.Increment(ref cancelZeroCalls);
        }

        CancelEntered?.Invoke();
        CancelRelease?.Invoke();
        if (CancelReturnErrorStatus is int status)
        {
            nint error = NewError(status, 0, 0, Context);
            lock (sync)
            {
                unreleasedCancelErrors.Add(error);
            }

            return error;
        }

        return 0;
    }

    private readonly HashSet<nint> unreleasedCancelErrors = [];

    internal int ReleasedCancelErrors
        => Volatile.Read(ref releasedCancelErrors);

    internal override nint GetError(nint authResult, out nint error)
    {
        lock (sync)
        {
            if (!authResultState.TryGetValue(authResult, out AuthResult? state))
            {
                error = 0;
                return NewError(6, 0, 0, Context);
            }

            if (state.HasError)
            {
                error = NewError(state.Error!.Status, state.Error.Code, state.Error.Tag, state.Error.Context);
            }
            else
            {
                error = 0;
            }

            return 0;
        }
    }

    internal override unsafe nint GetErrorCode(nint error, long* responseErrorCode)
    {
        Interlocked.Increment(ref getErrorCodeCalls);
        lock (sync)
        {
            if (!errors.TryGetValue(error, out ErrorInfo? info))
            {
                return NewError(6, 0, 0, Context);
            }

            *responseErrorCode = info.Code;
            return 0;
        }
    }

    internal override unsafe nint GetTag(nint error, int* responseErrorTag)
    {
        Interlocked.Increment(ref getTagCalls);
        lock (sync)
        {
            if (!errors.TryGetValue(error, out ErrorInfo? info))
            {
                return NewError(6, 0, 0, Context);
            }

            *responseErrorTag = info.Tag;
            return 0;
        }
    }

    internal override unsafe nint GetStatus(nint error, int* responseStatus)
    {
        Interlocked.Increment(ref getStatusCalls);
        lock (sync)
        {
            if (!errors.TryGetValue(error, out ErrorInfo? info))
            {
                return NewError(6, 0, 0, Context);
            }

            *responseStatus = info.Status;
            return 0;
        }
    }

    internal override unsafe nint GetContext(nint error, char* context, int* bufferSize)
    {
        Interlocked.Increment(ref getContextCalls);
        string text;
        lock (sync)
        {
            if (!errors.TryGetValue(error, out ErrorInfo? info))
            {
                return NewError(6, 0, 0, Context);
            }

            text = info.Context;
        }

        return CopyString(text, context, bufferSize);
    }

    internal override int ReleaseError(nint error)
    {
        if (ReleaseErrorFailure is int failure)
        {
            return failure;
        }

        lock (sync)
        {
            if (unreleasedCancelErrors.Remove(error))
            {
                Interlocked.Increment(ref releasedCancelErrors);
            }

            if (!errors.Remove(error))
            {
                Interlocked.Increment(ref doubleReleases);
                return 0;
            }
        }

        Interlocked.Increment(ref errorReleases);
        return 1;
    }

    internal override unsafe nint GetAccessToken(nint authResult, char* accessToken, int* bufferSize)
    {
        string token;
        lock (sync)
        {
            if (!authResultState.TryGetValue(authResult, out AuthResult? state) || state.HasError)
            {
                return NewError(6, 0, 0, Context);
            }

            token = state.Token;
        }

        return CopyString(token, accessToken, bufferSize);
    }

    internal override unsafe nint GetExpiresOn(nint authResult, long* accessTokenExpirationTime)
    {
        lock (sync)
        {
            if (!authResultState.TryGetValue(authResult, out AuthResult? state) || state.HasError)
            {
                return NewError(6, 0, 0, Context);
            }

            *accessTokenExpirationTime = state.ExpiresOn;
            return 0;
        }
    }

    internal override nint GetAccount(nint authResult, out nint account)
    {
        account = 0;
        return 0;
    }

    internal override nint ReleaseAuthResult(nint authResult)
    {
        Interlocked.Increment(ref releaseAuthResultCalls);
        lock (sync)
        {
            if (!authResults.Remove(authResult))
            {
                Interlocked.Increment(ref doubleReleases);
                return 0;
            }

            authResultState.Remove(authResult);
        }

        return ErrorOrSuccess(ReleaseAuthResultErrorStatus, 0, 0, Context);
    }

    internal override unsafe nint GetHomeAccountId(nint account, char* homeAccountId, int* bufferSize) =>
        CopyAccountString(account, homeAccountId, bufferSize, static item => item.HomeAccountId);

    internal override unsafe nint GetUserName(nint account, char* userName, int* bufferSize) =>
        CopyAccountString(account, userName, bufferSize, static item => item.UserName);

    internal override unsafe nint GetEnvironment(nint account, char* environment, int* bufferSize) =>
        CopyAccountString(account, environment, bufferSize, static item => item.Environment);

    private unsafe nint CopyAccountString(
        nint account, char* buffer, int* size, Func<TestAccount, string> select)
    {
        TestAccount value;
        lock (sync)
        {
            if (!accountValues.TryGetValue(account, out TestAccount? found))
            {
                return NewError(6, 0, 0, Context);
            }

            value = found;
        }

        return CopyString(select(value), buffer, size);
    }

    internal override nint ReleaseAccount(nint account)
    {
        Interlocked.Increment(ref releaseAccountCalls);
        lock (sync)
        {
            if (!accounts.Remove(account))
            {
                Interlocked.Increment(ref doubleReleases);
                return 0;
            }

            accountValues.Remove(account);
        }

        return ErrorOrSuccess(ReleaseAccountErrorStatus, 0, 0, Context);
    }

    internal override bool TryGetExport(nint module, string name)
    {
        return MissingExports.Contains(name) == false;
    }

    private unsafe nint CopyString(string value, char* buffer, int* size)
    {
        int needed = value.Length + 1;
        if (buffer == null || *size < needed)
        {
            *size = needed;
            // The buffer is too small: return an InsufficientBuffer error handle. The caller releases it.
            return NewError(10, 0, 0, Context);
        }

        for (int i = 0; i < value.Length; i++)
        {
            buffer[i] = value[i];
        }

        buffer[value.Length] = '\0';
        *size = needed;
        return 0;
    }

    private static bool Remove(HashSet<nint> set, nint handle)
    {
        return set.Remove(handle);
    }

}
