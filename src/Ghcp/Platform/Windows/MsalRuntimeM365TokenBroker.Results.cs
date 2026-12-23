using System.Globalization;

namespace Ghcp.Platform.Windows;

internal sealed partial class MsalRuntimeM365TokenBroker
{
    private M365BrokerResult<M365BrokerToken> ReadTokenResult(nint resultHandle)
    {
        unsafe
        {
            nint callError = abi.GetError(resultHandle, out nint errorHandle);
            if (callError != 0)
            {
                _ = abi.ReleaseError(callError);
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.Backend, "MSALRuntime result error could not be read");
            }

            if (errorHandle != 0)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(ReadError(errorHandle));
            }

            M365BrokerResult<string> token = ReadString(
                resultHandle, (target, buffer, size) => abi.GetAccessToken(target, buffer, size));
            if (token.Failure is { } tokenFailure)
            {
                return M365BrokerResults.Fail<M365BrokerToken>(tokenFailure);
            }

            if (string.IsNullOrEmpty(token.Value))
            {
                return M365BrokerResults.Fail<M365BrokerToken>(
                    M365FailureClass.Backend, "MSALRuntime returned an empty token");
            }

            long expiresOn = 0;
            nint expiryError = abi.GetExpiresOn(resultHandle, &expiresOn);
            if (expiryError != 0)
            {
                _ = abi.ReleaseError(expiryError);
            }

            DateTimeOffset expiry = expiresOn > 0 && expiresOn <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                ? DateTimeOffset.FromUnixTimeSeconds(expiresOn)
                : DateTimeOffset.MinValue;
            return M365BrokerResults.Success(new M365BrokerToken(token.Value, expiry));
        }
    }

    private M365BrokerResult<M365BrokerToken> ReadAuthError(nint errorHandle) =>
        M365BrokerResults.Fail<M365BrokerToken>(ReadError(errorHandle));

    private M365BrokerResult<AccountBatch> ReadDiscoverError(nint errorHandle) =>
        M365BrokerResults.Fail<AccountBatch>(ReadError(errorHandle));

    private M365BrokerResult<AccountBatch> ReadDiscoverResult(nint resultHandle, AccountBatch batch)
    {
        unsafe
        {
            nint callError = abi.GetDiscoverAccountsError(resultHandle, out nint errorHandle);
            if (callError != 0)
            {
                _ = abi.ReleaseError(callError);
                return M365BrokerResults.Fail<AccountBatch>(
                    M365FailureClass.Backend, "MSALRuntime discovery error could not be read");
            }

            if (errorHandle != 0)
            {
                return M365BrokerResults.Fail<AccountBatch>(ReadError(errorHandle));
            }

            for (int index = 0; index < 10000; index++)
            {
                nint atError = abi.GetDiscoverAccountsAt(resultHandle, index, out nint account);
                if (atError != 0)
                {
                    M365BrokerFailure failure = ReadError(atError);
                    return M365BrokerResults.Fail<AccountBatch>(failure);
                }

                if (account == 0)
                {
                    break;
                }

                batch.Add(account);
                M365BrokerResult<string> home = ReadString(
                    account, (target, buffer, size) => abi.GetHomeAccountId(target, buffer, size));
                if (home.Failure is { } homeFailure)
                {
                    return M365BrokerResults.Fail<AccountBatch>(homeFailure);
                }

                M365BrokerResult<string> user = ReadString(
                    account, (target, buffer, size) => abi.GetUserName(target, buffer, size));
                if (user.Failure is { } userFailure)
                {
                    return M365BrokerResults.Fail<AccountBatch>(userFailure);
                }

                M365BrokerResult<string> environment = ReadString(
                    account, (target, buffer, size) => abi.GetEnvironment(target, buffer, size));
                if (environment.Failure is { } environmentFailure)
                {
                    return M365BrokerResults.Fail<AccountBatch>(environmentFailure);
                }

                if (string.IsNullOrEmpty(home.Value))
                {
                    Interlocked.Increment(ref ignoredAccounts);
                    continue;
                }

                batch.SetAccount(index, new M365BrokerAccount(home.Value, user.Value ?? "", environment.Value ?? ""));
            }

            return M365BrokerResults.Success(batch);
        }
    }

    private unsafe M365BrokerResult<string> ReadString(nint target, StringGetter getter)
    {
        int size = 0;
        nint probe = getter(target, null, &size);
        if (probe != 0)
        {
            bool handedToReadError = false;
            try
            {
                int status = 0;
                ReleaseReturned(abi.GetStatus(probe, &status));
                if (status != 10)
                {
                    handedToReadError = true;
                    return M365BrokerResults.Fail<string>(ReadError(probe));
                }
            }
            finally
            {
                if (!handedToReadError)
                {
                    _ = abi.ReleaseError(probe);
                }
            }

            if (size <= 0)
            {
                return M365BrokerResults.Fail<string>(
                    M365FailureClass.Backend, "MSALRuntime string property is unavailable");
            }
        }

        if (size <= 0)
        {
            return M365BrokerResults.Success("");
        }

        var buffer = new char[size];
        fixed (char* pointer = buffer)
        {
            int capacity = size;
            nint error = getter(target, pointer, &capacity);
            if (error != 0)
            {
                return M365BrokerResults.Fail<string>(ReadError(error));
            }

            size = capacity;
        }

        int length = Math.Min(size, buffer.Length);
        if (length > 0 && buffer[length - 1] == '\0')
        {
            length--;
        }

        return M365BrokerResults.Success(new string(buffer, 0, Math.Max(0, length)));
    }

    private unsafe M365BrokerFailure ReadError(nint errorHandle)
    {
        try
        {
            int status = 0;
            long code = 0;
            int tag = 0;
            nint statusError = abi.GetStatus(errorHandle, &status);
            ReleaseReturned(statusError);
            nint codeError = abi.GetErrorCode(errorHandle, &code);
            ReleaseReturned(codeError);
            nint tagError = abi.GetTag(errorHandle, &tag);
            ReleaseReturned(tagError);
            ReadContextDiscarded(errorHandle);
            int? failureCode = code != 0 && code >= int.MinValue && code <= int.MaxValue ? (int)code : status;
            string cause = string.Create(
                CultureInfo.InvariantCulture,
                $"MSALRuntime error status {status} code 0x{code:X} tag 0x{(uint)tag:X8}");
            return new M365BrokerFailure(ClassifyStatus(status), failureCode, cause);
        }
        finally
        {
            // The decoded handle belongs to this method on the throwing path too, so a failed read never
            // leaks the native error object that the caller already handed over.
            _ = abi.ReleaseError(errorHandle);
        }
    }

    private unsafe void ReadContextDiscarded(nint errorHandle)
    {
        int size = 0;
        nint probe = abi.GetContext(errorHandle, null, &size);
        if (probe != 0)
        {
            _ = abi.ReleaseError(probe);
        }

        if (size <= 0)
        {
            return;
        }

        var buffer = new char[size];
        fixed (char* pointer = buffer)
        {
            int capacity = size;
            nint error = abi.GetContext(errorHandle, pointer, &capacity);
            if (error != 0)
            {
                _ = abi.ReleaseError(error);
            }
        }
    }
}
