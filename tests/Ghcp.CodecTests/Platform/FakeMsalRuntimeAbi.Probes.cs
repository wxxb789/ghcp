using System.Collections.Concurrent;

namespace Ghcp.CodecTests.Platform;

internal sealed partial class FakeMsalRuntimeAbi
{
    private readonly ConcurrentQueue<string> callLog = new();

    internal IReadOnlyList<string> Calls => callLog.ToArray();

    internal Action<nint>? GetUserNameHook { get; set; }

    internal Action? GetEnvironmentHook { get; set; }

    internal void RecordCall(string call) => callLog.Enqueue(call);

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
