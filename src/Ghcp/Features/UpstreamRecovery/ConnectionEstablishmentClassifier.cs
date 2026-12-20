using System.Net.Sockets;
using System.Security.Authentication;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UpstreamRecovery;

internal static class ConnectionEstablishmentClassifier
{
    internal static string? Classify(Exception error)
    {
        if (ProxyErrorMapping.IsTimeoutLike(error))
        {
            return null;
        }

        return Walk(error, 0) switch
        {
            Result.Dns => "dns",
            Result.Refused => "connection-refused",
            _ => null,
        };
    }

    private static Result Walk(Exception error, int depth)
    {
        switch (error)
        {
            case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain }:
                return Result.Dns;
            case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                return Result.Refused;
            case AuthenticationException or TimeoutException or OperationCanceledException:
            case SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.TimedOut }:
            case HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError }:
                return Result.Disqualified;
        }

        if (depth == 5)
        {
            return Result.None;
        }

        if (error is AggregateException aggregate)
        {
            Result first = Result.None;
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                Result result = Walk(inner, depth + 1);
                if (result == Result.Disqualified)
                {
                    return result;
                }

                if (first == Result.None)
                {
                    first = result;
                }
            }

            return first;
        }

        return error.InnerException is { } cause ? Walk(cause, depth + 1) : Result.None;
    }

    private enum Result { None, Dns, Refused, Disqualified }
}
