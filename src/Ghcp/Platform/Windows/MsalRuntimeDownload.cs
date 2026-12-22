using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace Ghcp.Platform.Windows;

internal sealed class MsalRuntimeDownload(
    HttpClient client,
    TimeProvider timeProvider,
    Uri? primaryFeed = null,
    Uri? fallbackFeed = null,
    Func<Uri, bool>? allowedRedirect = null,
    TimeSpan? timeout = null,
    string packageHash = MsalRuntimePins.PackageSha256,
    int limit = 64 * 1024 * 1024)
{
    internal const string FailurePrefix = "could not read package: ";
    internal const string KindLengthMismatch = "length-mismatch";
    internal const string KindConnectionReset = "connection-reset";
    internal const string KindTimeout = "timeout";
    internal const string KindHttpStatus = "http-status";
    internal const string KindTls = "tls";
    internal const string KindConnection = "connection";
    internal const string KindLimit = "limit";
    internal const string KindRedirect = "redirect";

    internal static bool IsNuGetRedirect(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        (uri.IdnHost.Equals("nuget.org", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".nuget.org", StringComparison.OrdinalIgnoreCase));

    internal static string Classify(Exception exception)
    {
        bool reset = false;
        bool ended = false;
        bool tls = false;
        bool timeout = false;
        bool status = false;
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException
                {
                    SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted
                })
            {
                reset = true;
            }
            else if (current is HttpRequestException request)
            {
                ended |= request.HttpRequestError == HttpRequestError.ResponseEnded;
                tls |= request.HttpRequestError == HttpRequestError.SecureConnectionError;
                status |= request.StatusCode is not null;
            }
            else if (current is HttpIOException io)
            {
                ended |= io.HttpRequestError == HttpRequestError.ResponseEnded;
                tls |= io.HttpRequestError == HttpRequestError.SecureConnectionError;
            }
            else if (current is AuthenticationException)
            {
                tls = true;
            }
            else if (current is TimeoutException or OperationCanceledException)
            {
                timeout = true;
            }
        }

        if (reset)
        {
            return KindConnectionReset;
        }

        if (ended)
        {
            return KindLengthMismatch;
        }

        if (tls)
        {
            return KindTls;
        }

        if (timeout)
        {
            return KindTimeout;
        }

        if (status)
        {
            return KindHttpStatus;
        }

        return KindConnection;
    }

    internal static string Describe(Exception exception) => FailurePrefix + Classify(exception);

    internal async Task FetchAsync(
        Stream destination,
        Action<string>? notice,
        Func<bool>? isAbandoned,
        CancellationToken cancellationToken)
    {
        void ThrowIfCancelled(CancellationToken current)
        {
            current.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(120), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        CancellationToken token = linked.Token;
        try
        {
            ThrowIfCancelled(token);
            notice?.Invoke(
                "ghcp fetches " + MsalRuntimePins.PackageId + " " + MsalRuntimePins.Version +
                " from nuget.org under the Microsoft Software License Terms: https://www.nuget.org/packages/" +
                MsalRuntimePins.PackageId + "/" + MsalRuntimePins.Version + "/License");
            ThrowIfCancelled(token);

            HttpResponseMessage? primary = null;
            bool useFallback;
            try
            {
                primary = await RequestAsync(primaryFeed ?? new Uri(MsalRuntimePins.PrimaryFeed), isAbandoned, token);
                useFallback = primary.StatusCode == HttpStatusCode.NotFound || (int)primary.StatusCode >= 500;
            }
            catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested && !deadline.IsCancellationRequested && isAbandoned?.Invoke() != true)
            {
                useFallback = true;
            }

            using (primary)
            {
                if (useFallback)
                {
                    ThrowIfCancelled(token);
                    using HttpResponseMessage fallback =
                        await RequestAsync(fallbackFeed ?? new Uri(MsalRuntimePins.FallbackFeed), isAbandoned, token);
                    await CopyAndVerifyAsync(fallback, destination, isAbandoned, token);
                }
                else
                {
                    await CopyAndVerifyAsync(primary!, destination, isAbandoned, token);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || isAbandoned?.Invoke() == true)
        {
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested || isAbandoned?.Invoke() == true)
        {
            throw new OperationCanceledException("MSALRuntime fetch cancelled.", ex, cancellationToken);
        }
        catch (Exception ex) when (deadline.IsCancellationRequested)
        {
            throw new MsalRuntimeDownloadException(FailurePrefix + KindTimeout, ex);
        }
        catch (MsalRuntimeDownloadException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new MsalRuntimeDownloadException(Describe(ex), ex);
        }
    }

    internal Task FetchAsync(Stream destination, Action<string>? notice, CancellationToken cancellationToken) =>
        FetchAsync(destination, notice, isAbandoned: null, cancellationToken);

    private async Task<HttpResponseMessage> RequestAsync(
        Uri uri, Func<bool>? isAbandoned, CancellationToken cancellationToken)
    {
        for (int redirects = 0; ; redirects++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            HttpResponseMessage response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
            {
                return response;
            }

            using (response)
            {
                Uri? location = response.Headers.Location;
                if (redirects >= 3 || location is null ||
                    !Uri.TryCreate(uri, location, out Uri? next) || next.Scheme != Uri.UriSchemeHttps ||
                    !(allowedRedirect ?? IsNuGetRedirect)(next))
                {
                    throw new MsalRuntimeDownloadException(FailurePrefix + KindRedirect);
                }

                uri = next;
            }
        }
    }

    private async Task CopyAndVerifyAsync(
        HttpResponseMessage response, Stream destination, Func<bool>? isAbandoned, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (isAbandoned?.Invoke() == true)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length > limit)
        {
            throw new MsalRuntimeDownloadException(FailurePrefix + KindLimit);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[64 * 1024];
        long total = 0;
        long written = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            if (isAbandoned?.Invoke() == true)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            long remaining = limit - total;
            if (remaining < 0)
            {
                throw new MsalRuntimeDownloadException(FailurePrefix + KindLimit);
            }

            int accepted = (int)Math.Min(read, remaining);
            if (accepted > 0)
            {
                hash.AppendData(buffer.AsSpan(0, accepted));
                await destination.WriteAsync(buffer.AsMemory(0, accepted), cancellationToken);
                written += accepted;
            }

            total += read;
            if (total > limit)
            {
                throw new MsalRuntimeDownloadException(FailurePrefix + KindLimit);
            }
        }

        if (length.HasValue && total != length)
        {
            throw new MsalRuntimeDownloadException(FailurePrefix + KindLengthMismatch);
        }

        if (written != total)
        {
            throw new MsalRuntimeDownloadException(FailurePrefix + KindLimit);
        }

        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != packageHash)
        {
            throw new InvalidDataException("nupkg pin mismatch");
        }
    }
}
