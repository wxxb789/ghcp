using System.Net.Http;
using System.Net.Sockets;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The canary's own assertions. Every network call is expected to throw one of three exception families
/// (derived types included), so a canary test passes without a detector and can only fail because a hook
/// flagged the attempt.
/// </summary>
internal static class ExpectedFailure
{
    public static async Task<Exception?> Capture(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    public static void AssertConnectFailure(Exception? exception)
    {
        if (exception is SocketException or OperationCanceledException or HttpRequestException)
        {
            return;
        }

        throw new InvalidOperationException(
            "expected SocketException, OperationCanceledException or HttpRequestException, got "
                + (exception?.GetType().FullName ?? "no exception")
        );
    }

    public static void AssertMessage(Exception? exception, string fragment)
    {
        if (exception is not null && exception.Message.Contains(fragment, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException(
            "expected an exception containing \""
                + fragment
                + "\", got "
                + (exception?.Message ?? "no exception")
        );
    }

    public static void AssertDnsFailure(Exception? exception)
    {
        if (exception is SocketException)
        {
            return;
        }

        throw new InvalidOperationException(
            "expected SocketException from the reverse lookup, got " + (exception?.GetType().FullName ?? "no exception")
        );
    }
}
