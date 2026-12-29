using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ghcp.LoadClient;

public static class LoadClientProgram
{
    public static async Task<int> Main(string[] args)
    {
        var url = new Option<string>("--url")
        {
            Description = "Endpoint to post to.",
            Required = true,
        };
        var body = new Option<string>("--body")
        {
            Description = "Request body file.",
            Required = true,
        };
        var target = new Option<string>("--target")
        {
            Description = "Target label written to the result.",
            DefaultValueFactory = _ => "unknown",
        };
        var concurrency = new Option<int>("--concurrency")
        {
            Description = "Parallel client count.",
            DefaultValueFactory = _ => 1,
        };
        var requests = new Option<int>("--requests")
        {
            Description = "Measured request count when --duration is not set.",
            DefaultValueFactory = _ => 10_000,
        };
        var warmup = new Option<int>("--warmup")
        {
            Description = "Warmup request count when --warmup-seconds is not set.",
            DefaultValueFactory = _ => 1_000,
        };
        var duration = new Option<double>("--duration")
        {
            Description = "Measured window in seconds (closed loop); 0 uses --requests.",
            DefaultValueFactory = _ => 0.0,
        };
        var warmupSeconds = new Option<double>("--warmup-seconds")
        {
            Description = "Warmup window in seconds (closed loop); 0 uses --warmup.",
            DefaultValueFactory = _ => 0.0,
        };
        var bearer = new Option<string?>("--bearer")
        {
            Description = "Copilot bearer token to send (the mock enforces it for a direct target).",
        };
        var requestTimeout = new Option<double>("--request-timeout-seconds")
        {
            Description = "Upper bound for one request including its stream; 0 disables the bound. A timeout is counted as an error.",
            DefaultValueFactory = _ => 60.0,
        };
        var resultFile = new Option<string>("--result-file")
        {
            Description = "Path the result JSON is written to; the sample array outgrows a captured pipe.",
            Required = true,
        };

        var root = new RootCommand("ghcp-load - macro load client.");
        root.Options.Add(url);
        root.Options.Add(body);
        root.Options.Add(target);
        root.Options.Add(concurrency);
        root.Options.Add(requests);
        root.Options.Add(warmup);
        root.Options.Add(duration);
        root.Options.Add(warmupSeconds);
        root.Options.Add(bearer);
        root.Options.Add(requestTimeout);
        root.Options.Add(resultFile);

        root.SetAction(parseResult => RunAsync(
            parseResult.GetValue(target)!,
            parseResult.GetValue(url)!,
            parseResult.GetValue(body)!,
            parseResult.GetValue(concurrency),
            parseResult.GetValue(requests),
            parseResult.GetValue(warmup),
            parseResult.GetValue(duration),
            parseResult.GetValue(warmupSeconds),
            parseResult.GetValue(bearer),
            parseResult.GetValue(resultFile)!,
            parseResult.GetValue(requestTimeout)));

        return await root.Parse(args).InvokeAsync();
    }

    private static async Task<int> RunAsync(
        string target,
        string url,
        string bodyPath,
        int concurrency,
        int requests,
        int warmup,
        double durationSeconds,
        double warmupSeconds,
        string? bearer,
        string resultPath,
        double requestTimeoutSeconds)
    {
        if (concurrency < 1
            || requests < 1
            || warmup < 0
            || durationSeconds < 0
            || warmupSeconds < 0
            || requestTimeoutSeconds < 0)
        {
            Console.Error.WriteLine(
                "ghcp-load: --concurrency and --requests must be positive, --warmup/--duration/--warmup-seconds/--request-timeout-seconds non-negative");
            return 2;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            Console.Error.WriteLine($"ghcp-load: invalid --url {url}");
            return 2;
        }

        if (!File.Exists(bodyPath))
        {
            Console.Error.WriteLine($"ghcp-load: body file not found: {bodyPath}");
            return 2;
        }

        string fullResultPath = Path.GetFullPath(resultPath);

        if (Path.GetDirectoryName(fullResultPath) is not string resultDirectory || !Directory.Exists(resultDirectory))
        {
            Console.Error.WriteLine($"ghcp-load: result directory not found: {fullResultPath}");
            return 2;
        }

        var options = new LoadClientOptions(
            target,
            uri,
            Path.GetFullPath(bodyPath),
            concurrency,
            requests,
            warmup,
            bearer,
            durationSeconds,
            warmupSeconds,
            requestTimeoutSeconds);
        LoadClientResult result = await LoadClientRun.ExecuteAsync(options, CancellationToken.None);

        // The result, including every raw sample, only travels through the file: `bench macro` reads a
        // 200,000-request window that is several times the capture limit of a redirected pipe.
        await File.WriteAllTextAsync(fullResultPath, Serialize(result) + "\n");
        Console.Out.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"ghcp-load: {result.MeasuredRequests} measured, {result.Errors} errors, p50 {result.P50Us:0.###} us, p99 {result.P99Us:0.###} us, {result.RequestsPerSecond:0.0} req/s -> {fullResultPath}"));

        return 0;
    }

    private static string Serialize(LoadClientResult result)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            result.WriteJson(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
