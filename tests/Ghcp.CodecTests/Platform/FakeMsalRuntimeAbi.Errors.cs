namespace Ghcp.CodecTests.Platform;

internal sealed partial class FakeMsalRuntimeAbi
{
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

    private int errorReleaseAttempts;

    internal int ErrorReleaseAttempts => Volatile.Read(ref errorReleaseAttempts);

    internal override int ReleaseError(nint error)
    {
        Interlocked.Increment(ref errorReleaseAttempts);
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
}
