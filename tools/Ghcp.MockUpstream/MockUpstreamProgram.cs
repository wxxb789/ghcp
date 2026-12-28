using System.Security.Cryptography.X509Certificates;
using Ghcp.MockUpstream.Certificates;

namespace Ghcp.MockUpstream;

public static class MockUpstreamProgram
{
    private const string Usage =
        "usage: ghcp-mock --port <p> [--ttfb <ms>] [--inter-event <ms>] [--error-status <code>] "
        + "[--token-status <code>] [--api-base <url>] [--scenarios <dir>] "
        + "[--device-script <steps>] [--device-interval <s>] [--device-expires-in <s>] "
        + "[--token-refresh-in <s>] [--token-expires-at <unix>] [--omit-endpoints-api] "
        + "[--connect-proxy <port>] [--proxy-log <path>] [--socks-require-auth <user:pass>] "
        + "[--tls-port <port> --tls-dir <dir>] [--tls-front <port> --tls-dir <dir>] [--stamp-events] [--hold-stream] [--bench-model-limits] "
        + "[--nuget-package <path>] [--nuget-primary-status <code>] [--nuget-redirect-count <n>] "
        + "[--nuget-redirect-scheme <scheme>] [--nuget-redirect-host <host>] [--nuget-truncate] "
        + "[--nuget-reset] [--nuget-oversize-bytes <n>] [--nuget-lying-length] [--nuget-stall] "
        + "[--nuget-log <path>] [--messages-script <path>] [--capture <dir>]";

    public static async Task<int> Main(string[] args)
    {
        int port = 0;
        int ttfbMs = 0;
        int interEventMs = 0;
        int? errorStatus = null;
        int? tokenStatus = null;
        string? apiBaseOverride = null;
        string scenariosDirectory = "bench/scenarios";
        string? deviceScript = null;
        int deviceInterval = 5;
        int deviceExpiresIn = 900;
        int? tokenRefreshIn = null;
        long? tokenExpiresAt = null;
        bool omitEndpointsApi = false;
        int? connectProxyPort = null;
        int? tlsPort = null;
        int? tlsFrontPort = null;
        string? tlsDirectory = null;
        string? requiredSocksCredentials = null;
        string? proxyLogPath = null;
        bool holdStream = false;
        bool stampEvents = false;
        bool benchModelLimits = false;
        string? nugetPackagePath = null;
        int? nugetPrimaryStatus = null;
        int nugetRedirectCount = 0;
        string? nugetRedirectScheme = null;
        string? nugetRedirectHost = null;
        bool nugetTruncate = false;
        bool nugetReset = false;
        int nugetOversizeBytes = 0;
        bool nugetLyingLength = false;
        bool nugetStall = false;
        string? nugetLogPath = null;
        string? messagesScriptPath = null;
        string? captureDirectory = null;

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port":
                    case "-p":
                        port = NextInt(args, ref i);
                        break;
                    case "--ttfb":
                        ttfbMs = NextInt(args, ref i);
                        break;
                    case "--inter-event":
                        interEventMs = NextInt(args, ref i);
                        break;
                    case "--error-status":
                        errorStatus = NextInt(args, ref i);
                        break;
                    case "--token-status":
                        tokenStatus = NextInt(args, ref i);
                        break;
                    case "--api-base":
                        apiBaseOverride = args[++i];
                        break;
                    case "--scenarios":
                        scenariosDirectory = args[++i];
                        break;
                    case "--device-script":
                        deviceScript = args[++i];
                        break;
                    case "--device-interval":
                        deviceInterval = NextInt(args, ref i);
                        break;
                    case "--device-expires-in":
                        deviceExpiresIn = NextInt(args, ref i);
                        break;
                    case "--token-refresh-in":
                        tokenRefreshIn = NextInt(args, ref i);
                        break;
                    case "--token-expires-at":
                        tokenExpiresAt = long.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--omit-endpoints-api":
                        omitEndpointsApi = true;
                        break;
                    case "--connect-proxy":
                        connectProxyPort = NextInt(args, ref i);
                        break;
                    case "--socks-require-auth":
                        requiredSocksCredentials = args[++i];
                        break;
                    case "--tls-port":
                        tlsPort = NextInt(args, ref i);
                        break;
                    case "--tls-front":
                        tlsFrontPort = NextInt(args, ref i);
                        break;
                    case "--tls-dir":
                        tlsDirectory = args[++i];
                        break;
                    case "--stamp-events":
                        stampEvents = true;
                        break;
                    case "--bench-model-limits":
                        benchModelLimits = true;
                        break;
                    case "--proxy-log":
                        proxyLogPath = args[++i];
                        break;
                    case "--hold-stream":
                        holdStream = true;
                        break;
                    case "--nuget-package":
                        nugetPackagePath = args[++i];
                        break;
                    case "--nuget-primary-status":
                        nugetPrimaryStatus = NextInt(args, ref i);
                        break;
                    case "--nuget-redirect-count":
                        nugetRedirectCount = NextInt(args, ref i);
                        break;
                    case "--nuget-redirect-scheme":
                        nugetRedirectScheme = args[++i];
                        break;
                    case "--nuget-redirect-host":
                        nugetRedirectHost = args[++i];
                        break;
                    case "--nuget-truncate":
                        nugetTruncate = true;
                        break;
                    case "--nuget-reset":
                        nugetReset = true;
                        break;
                    case "--nuget-oversize-bytes":
                        nugetOversizeBytes = NextInt(args, ref i);
                        break;
                    case "--nuget-lying-length":
                        nugetLyingLength = true;
                        break;
                    case "--nuget-stall":
                        nugetStall = true;
                        break;
                    case "--nuget-log":
                        nugetLogPath = args[++i];
                        break;
                    case "--messages-script":
                        messagesScriptPath = args[++i];
                        break;
                    case "--capture":
                        captureDirectory = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine($"ghcp-mock: unknown option {args[i]}");
                        return 2;
                }
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException or OverflowException)
        {
            Console.Error.WriteLine("ghcp-mock: invalid option value");
            return 2;
        }

        bool hasTlsDirectory = !string.IsNullOrWhiteSpace(tlsDirectory);
        bool wantsTls = tlsPort is not null || tlsFrontPort is not null;

        if (tlsPort is < 1 or > 65535 || tlsFrontPort is < 1 or > 65535
            || tlsPort == port || tlsFrontPort == port
            || (tlsPort is not null && tlsFrontPort is not null)
            || wantsTls != hasTlsDirectory)
        {
            Console.Error.WriteLine("ghcp-mock: --tls-port or --tls-front must be distinct from --port and paired with --tls-dir");
            return 2;
        }

        if (requiredSocksCredentials is not null
            && (connectProxyPort is null || requiredSocksCredentials.IndexOf(':') is var separator
                && (separator <= 0 || separator == requiredSocksCredentials.Length - 1)))
        {
            Console.Error.WriteLine("ghcp-mock: --socks-require-auth requires --connect-proxy and a non-empty user and password");
            return 2;
        }

        if (Invalid(
                port,
                ttfbMs,
                interEventMs,
                errorStatus,
                tokenStatus,
                connectProxyPort,
                nugetPrimaryStatus,
                nugetRedirectCount,
                nugetOversizeBytes) is string problem)
        {
            Console.Error.WriteLine("ghcp-mock: " + problem);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var options = new MockUpstreamOptions
        {
            Port = port,
            TtfbMs = ttfbMs,
            InterEventMs = interEventMs,
            ErrorStatus = errorStatus,
            TokenStatus = tokenStatus,
            TokenRefreshIn = tokenRefreshIn,
            TokenExpiresAt = tokenExpiresAt,
            OmitEndpointsApi = omitEndpointsApi,
            DeviceCodeInterval = deviceInterval,
            DeviceCodeExpiresIn = deviceExpiresIn,
            DeviceScript = deviceScript,
            ApiBaseOverride = apiBaseOverride,
            ConnectProxyPort = connectProxyPort,
            TlsPort = tlsPort,
            TlsFrontPort = tlsFrontPort,
            TlsFrontDirectory = tlsFrontPort is null ? null : tlsDirectory,
            StampEvents = stampEvents,
            BenchModelLimits = benchModelLimits,
            RequiredSocksCredentials = requiredSocksCredentials,
            ProxyLogPath = proxyLogPath,
            HoldStreamUntilReleased = holdStream,
            NuGetPackagePath = nugetPackagePath,
            NuGetPrimaryStatus = nugetPrimaryStatus,
            NuGetRedirectCount = nugetRedirectCount,
            NuGetRedirectScheme = nugetRedirectScheme,
            NuGetRedirectHost = nugetRedirectHost,
            NuGetTruncate = nugetTruncate,
            NuGetReset = nugetReset,
            NuGetOversizeBytes = nugetOversizeBytes,
            NuGetLyingLength = nugetLyingLength,
            NuGetStall = nugetStall,
            NuGetLogPath = nugetLogPath,
            MessagesScriptPath = messagesScriptPath,
            ScenariosDirectory = scenariosDirectory,
            CaptureDirectory = captureDirectory ?? Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR"),
        };

        using X509Certificate2? tlsLeaf = tlsPort is null || tlsDirectory is null ? null : TestCertificateAuthority.CreateTlsBundle(tlsDirectory);
        WebApplication app = MockUpstreamApplication.Create(options, configureBuilder: null, tlsLeaf);
        if (holdStream)
        {
            app.MapPost("/__mock/release-stream", (MockStreamGate gate) =>
            {
                gate.Release();
                return Results.NoContent();
            });
        }

        Console.Out.WriteLine($"ghcp-mock listening on {MockUpstreamApplication.BuildUrl(port)}");
        await app.RunAsync();
        return 0;
    }

    private static int NextInt(string[] args, ref int index) =>
        int.Parse(args[++index], System.Globalization.CultureInfo.InvariantCulture);

    private static string? Invalid(
        int port,
        int ttfbMs,
        int interEventMs,
        int? errorStatus,
        int? tokenStatus,
        int? connectProxyPort,
        int? nugetPrimaryStatus,
        int nugetRedirectCount,
        int nugetOversizeBytes)
    {
        if (port is < 1 or > 65535)
        {
            return $"--port must be between 1 and 65535 (got {port})";
        }

        if (ttfbMs < 0)
        {
            return $"--ttfb must not be negative (got {ttfbMs})";
        }

        if (interEventMs < 0)
        {
            return $"--inter-event must not be negative (got {interEventMs})";
        }

        if (errorStatus is int error and (< 100 or > 599))
        {
            return $"--error-status must be an HTTP status code (got {error})";
        }

        if (tokenStatus is int token and (< 100 or > 599))
        {
            return $"--token-status must be an HTTP status code (got {token})";
        }

        if (nugetPrimaryStatus is int nugetStatus and (< 200 or > 599))
        {
            return $"--nuget-primary-status must be a final HTTP status code between 200 and 599 (got {nugetStatus})";
        }

        if (nugetRedirectCount < 0)
        {
            return $"--nuget-redirect-count must not be negative (got {nugetRedirectCount})";
        }

        if (nugetOversizeBytes < 0)
        {
            return $"--nuget-oversize-bytes must not be negative (got {nugetOversizeBytes})";
        }

        if (connectProxyPort is int proxyPort and (< 1 or > 65535))
        {
            return $"--connect-proxy must be a port (got {proxyPort})";
        }

        return null;
    }
}
