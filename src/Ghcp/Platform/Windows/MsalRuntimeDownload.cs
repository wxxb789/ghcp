using System.Net;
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
    internal static bool IsNuGetRedirect(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        (uri.IdnHost.Equals("nuget.org", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".nuget.org", StringComparison.OrdinalIgnoreCase));

    internal async Task FetchAsync(Stream destination, Action<string>? notice, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(120), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        CancellationToken token = linked.Token;
        token.ThrowIfCancellationRequested();
        notice?.Invoke(
            "ghcp fetches Microsoft.Identity.Client.NativeInterop " + MsalRuntimePins.Version +
            " from nuget.org under the Microsoft Software License Terms: https://www.nuget.org/packages/" +
            "Microsoft.Identity.Client.NativeInterop/" + MsalRuntimePins.Version + "/License");

        try
        {
            using HttpResponseMessage primary = await RequestAsync(primaryFeed ?? new Uri(MsalRuntimePins.PrimaryFeed), token);
            if (primary.StatusCode == HttpStatusCode.NotFound || (int)primary.StatusCode >= 500)
            {
                primary.Dispose();
                using HttpResponseMessage fallback = await RequestAsync(fallbackFeed ?? new Uri(MsalRuntimePins.FallbackFeed), token);
                await CopyAndVerifyAsync(fallback, destination, token);
            }
            else
            {
                await CopyAndVerifyAsync(primary, destination, token);
            }
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("MSALRuntime fetch deadline expired.", ex);
        }
    }

    private async Task<HttpResponseMessage> RequestAsync(Uri uri, CancellationToken cancellationToken)
    {
        for (int redirects = 0; ; redirects++)
        {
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
                    throw new InvalidDataException("MSALRuntime feed redirect refused.");
                }

                uri = next;
            }
        }
    }

    private async Task CopyAndVerifyAsync(HttpResponseMessage response, Stream destination, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length > limit)
        {
            throw new InvalidDataException("MSALRuntime package exceeds the download limit.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[64 * 1024];
        long total = 0;
        long written = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            long remaining = limit - total;
            if (remaining < 0)
            {
                throw new InvalidDataException("MSALRuntime package exceeds the download limit.");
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
                throw new InvalidDataException("MSALRuntime package exceeds the download limit.");
            }
        }

        if (length.HasValue && total != length)
        {
            throw new InvalidDataException("MSALRuntime package length mismatch.");
        }

        if (written != total)
        {
            throw new InvalidDataException("MSALRuntime package exceeds the download limit.");
        }

        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != packageHash)
        {
            throw new InvalidDataException("nupkg pin mismatch");
        }
    }
}
