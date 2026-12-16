namespace Ghcp.MockUpstream;

public static class MockUpstreamProgram
{
    public static async Task<int> Main(string[] args)
    {
        int port = 0;
        int ttfbMs = 0;
        int interEventMs = 0;
        int? errorStatus = null;
        int? tokenStatus = null;
        string? apiBaseOverride = null;
        string scenariosDirectory = "bench/scenarios";

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port":
                    case "-p":
                        port = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--ttfb":
                        ttfbMs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--inter-event":
                        interEventMs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--error-status":
                        errorStatus = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--token-status":
                        tokenStatus = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--api-base":
                        apiBaseOverride = args[++i];
                        break;
                    case "--scenarios":
                        scenariosDirectory = args[++i];
                        break;
                    default:
                        Console.Error.WriteLine($"ghcp-mock: unknown option {args[i]}");
                        return 2;
                }
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException)
        {
            Console.Error.WriteLine("ghcp-mock: invalid option value");
            return 2;
        }

        if (port is < 1 or > 65535)
        {
            Console.Error.WriteLine(
                "usage: ghcp-mock --port <p> [--ttfb <ms>] [--inter-event <ms>] [--error-status <code>] "
                + "[--token-status <code>] [--api-base <url>] [--scenarios <dir>]");
            return 2;
        }

        var options = new MockUpstreamOptions
        {
            Port = port,
            TtfbMs = ttfbMs,
            InterEventMs = interEventMs,
            ErrorStatus = errorStatus,
            TokenStatus = tokenStatus,
            ApiBaseOverride = apiBaseOverride,
            ScenariosDirectory = scenariosDirectory,
            CaptureDirectory = Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR"),
        };

        WebApplication app = MockUpstreamApplication.Create(options, configureBuilder: null);
        Console.Out.WriteLine($"ghcp-mock listening on {MockUpstreamApplication.BuildUrl(port)}");
        await app.RunAsync();
        return 0;
    }
}
