using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.CodecTests.Platform;

internal sealed partial class FakeMsalRuntimeAbi
{
    [ThreadStatic]
    private static int callbackDepth;

    private readonly ConcurrentQueue<string> callLog = new();
    private readonly ConcurrentQueue<string> callbackViolations = new();
    private readonly List<(string Key, string Value)> additionalParameters = [];
    private int shutdownInCallbackCalls;

    internal IReadOnlyList<string> Calls => callLog.ToArray();

    internal static bool InCallback => callbackDepth > 0;

    internal int ShutdownInCallbackCalls => Volatile.Read(ref shutdownInCallbackCalls);

    internal int CallbackViolations => callbackViolations.Count;

    internal Action<nint>? GetUserNameHook { get; set; }

    internal Action? GetEnvironmentHook { get; set; }

    internal int? SetAdditionalParameterErrorStatus { get; set; }

    internal int? StringProbeErrorStatus { get; set; }

    internal IReadOnlyList<(string Key, string Value)> AdditionalParameters
    {
        get
        {
            lock (sync)
            {
                return [.. additionalParameters];
            }
        }
    }

    internal override nint SetAdditionalParameter(nint authParameters, string key, string value)
    {
        lock (sync)
        {
            additionalParameters.Add((key, value));
        }

        return ErrorOrSuccess(SetAdditionalParameterErrorStatus, 0, 0, Context);
    }

    internal void RecordCall(string call) => callLog.Enqueue(call);

    internal void AssertNoCallbackViolations()
    {
        if (!callbackViolations.IsEmpty)
        {
            throw new InvalidOperationException(
                "Forbidden native API called inside the completion callback: " +
                string.Join(", ", callbackViolations));
        }
    }

    private static unsafe void InvokeTracked(nint callback, nint callbackData, nint result)
    {
        callbackDepth++;
        try
        {
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)callback)(result, callbackData);
        }
        finally
        {
            callbackDepth--;
        }
    }

    private bool RecordShutdownInCallback()
    {
        if (callbackDepth == 0)
        {
            return false;
        }

        RecordCall("shutdown-INSIDE-native-callback");
        callbackViolations.Enqueue("shutdown");
        Interlocked.Increment(ref shutdownInCallbackCalls);
        Interlocked.Increment(ref shutdownCalls);
        return true;
    }

    internal override unsafe nint GetHomeAccountId(nint account, char* homeAccountId, int* bufferSize)
    {
        RecordCall("get-home");
        return CopyAccountString(account, homeAccountId, bufferSize, static item => item.HomeAccountId);
    }

    internal override unsafe nint GetUserName(nint account, char* userName, int* bufferSize)
    {
        RecordCall("get-user");
        GetUserNameHook?.Invoke(account);
        return CopyAccountString(account, userName, bufferSize, static item => item.UserName);
    }

    internal override unsafe nint GetEnvironment(nint account, char* environment, int* bufferSize)
    {
        RecordCall("get-env");
        GetEnvironmentHook?.Invoke();
        return CopyAccountString(account, environment, bufferSize, static item => item.Environment);
    }

    private unsafe nint CopyAccountString(nint account, char* buffer, int* size, Func<TestAccount, string> select)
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
}
