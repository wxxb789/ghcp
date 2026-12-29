using System.Text;
using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.DashboardShell;

/// <summary>
/// Serves the embedded Dashboard shell and its three fixed assets (0017a). The shell HTML carries the
/// CSP; assets carry the five base headers and a precompressed variant chosen from Accept-Encoding.
/// Without embedded UI the shell answers the 503 HTML page and the assets the JSON error envelope.
/// </summary>
public sealed class DashboardShellHandler
{
    /// <summary>The exact shell CSP (nine directives); assets and JSON envelope never carry it.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; object-src 'none'";

    private const string NotBuiltHtml =
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Dashboard not built</title></head>"
        + "<body><h1>Dashboard not built</h1><p>Run <code>dotnet fsi build.fsx -- ui</code> to build the Dashboard in a source checkout.</p></body></html>";

    private const string NotBuiltJson =
        """{"error":{"message":"Dashboard UI is not built.","type":"invalid_request_error"}}""";

    private static readonly byte[] NotBuiltHtmlBytes = Encoding.UTF8.GetBytes(NotBuiltHtml);
    private static readonly byte[] NotBuiltJsonBytes = Encoding.UTF8.GetBytes(NotBuiltJson);

    private readonly DashboardAssetIndex index;

    public DashboardShellHandler(DashboardAssetIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        this.index = index;
    }

    public Task WriteShellAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DashboardBaseHeaders.Apply(context.Response);
        if (!index.TryGet(DashboardAssetIndex.IndexPath, out DashboardShellAsset indexAsset))
        {
            return WriteNotBuiltHtmlAsync(context);
        }

        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = indexAsset.ContentType;
        response.Headers.Vary = "Accept-Encoding";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        return response.Body.WriteAsync(indexAsset.Raw, context.RequestAborted).AsTask();
    }

    public Task WriteAssetAsync(HttpContext context, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        DashboardBaseHeaders.Apply(context.Response);
        if (!index.TryGet(path, out DashboardShellAsset asset))
        {
            return WriteNotBuiltJsonAsync(context);
        }

        string encoding = SelectEncoding(context.Request.Headers.AcceptEncoding);
        ReadOnlyMemory<byte> payload = encoding switch
        {
            "br" => asset.Brotli,
            "gzip" => asset.Gzip,
            _ => asset.Raw,
        };

        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = asset.ContentType;
        response.Headers.Vary = "Accept-Encoding";
        if (!string.Equals(encoding, "identity", StringComparison.Ordinal))
        {
            response.Headers.ContentEncoding = encoding;
        }

        return response.Body.WriteAsync(payload, context.RequestAborted).AsTask();
    }

    /// <summary>
    /// Brotli is preferred, then gzip, else identity; `q=0` (or an absent token without `*`) makes a
    /// coding unacceptable. Identity is always the fallback: the shell never answers 406.
    /// </summary>
    private static string SelectEncoding(StringValues acceptEncoding)
    {
        if (acceptEncoding.Count == 0)
        {
            return "identity";
        }

        double brotli = -1;
        double gzip = -1;
        double wildcard = -1;
        foreach (string? value in acceptEncoding)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            foreach (string part in value.Split(','))
            {
                string segment = part.Trim();
                if (segment.Length == 0)
                {
                    continue;
                }

                string token = segment;
                double quality = 1;
                int parameters = segment.IndexOf(';', StringComparison.Ordinal);
                if (parameters >= 0)
                {
                    token = segment[..parameters].Trim();
                    quality = ParseQuality(segment[(parameters + 1)..]);
                }

                switch (token.ToLowerInvariant())
                {
                    case "br":
                        brotli = quality;
                        break;
                    case "gzip":
                    case "x-gzip":
                        gzip = quality;
                        break;
                    case "*":
                        wildcard = quality;
                        break;
                }
            }
        }

        if (Effective(brotli) > 0)
        {
            return "br";
        }

        if (Effective(gzip) > 0)
        {
            return "gzip";
        }

        return "identity";

        double Effective(double explicitQuality) =>
            explicitQuality >= 0 ? explicitQuality : Math.Max(wildcard, 0);
    }

    private static double ParseQuality(string parameters)
    {
        foreach (string parameter in parameters.Split(';'))
        {
            string value = parameter.Trim();
            if (!value.StartsWith("q=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return double.TryParse(
                value[2..],
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,
                out double quality)
                ? quality
                : 0;
        }

        return 1;
    }

    private static Task WriteNotBuiltHtmlAsync(HttpContext context)
    {
        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        return response.Body.WriteAsync(NotBuiltHtmlBytes, context.RequestAborted).AsTask();
    }

    private static Task WriteNotBuiltJsonAsync(HttpContext context)
    {
        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.ContentType = "application/json";
        return response.Body.WriteAsync(NotBuiltJsonBytes, context.RequestAborted).AsTask();
    }
}
