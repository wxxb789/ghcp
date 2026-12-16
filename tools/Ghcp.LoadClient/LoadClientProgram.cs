using System.CommandLine;
using System.CommandLine.Parsing;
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
            Description = "Measured request count.",
            DefaultValueFactory = _ => 10_000,
        };
        var warmup = new Option<int>("--warmup")
        {
            Description = "Warmup request count (not measured).",
            DefaultValueFactory = _ => 1_000,
        };
        var bearer = new Option<string?>("--bearer")
        {
            Description = "Copilot bearer token to send (the mock enforces it for a direct target).",
        };
        var output = new Option<string?>("--output")
        {
            Description = "Also write the result JSON to this path.",
        };

        var root = new RootCommand("ghcp-load - macro load client.");
        root.Options.Add(url);
        root.Options.Add(body);
        root.Options.Add(target);
        root.Options.Add(concurrency);
        root.Options.Add(requests);
        root.Options.Add(warmup);
        root.Options.Add(bearer);
        root.Options.Add(output);

        root.SetAction(parseResult => RunAsync(
            parseResult.GetValue(target)!,
            parseResult.GetValue(url)!,
            parseResult.GetValue(body)!,
            parseResult.GetValue(concurrency),
            parseResult.GetValue(requests),
            parseResult.GetValue(warmup),
            parseResult.GetValue(bearer),
            parseResult.GetValue(output)));

        return await root.Parse(args).InvokeAsync();
    }

    private static async Task<int> RunAsync(
        string target,
        string url,
        string bodyPath,
        int concurrency,
        int requests,
        int warmup,
        string? bearer,
        string? outputPath)
    {
        if (concurrency < 1 || requests < 1 || warmup < 0)
        {
            Console.Error.WriteLine("ghcp-load: --concurrency and --requests must be positive, --warmup non-negative");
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

        var options = new LoadClientOptions(target, uri, Path.GetFullPath(bodyPath), concurrency, requests, warmup, bearer, outputPath);
        LoadClientResult result = await LoadClientRun.ExecuteAsync(options, CancellationToken.None);

        string json = Serialize(result);
        Console.Out.WriteLine(json);

        if (!string.IsNullOrEmpty(outputPath))
        {
            await File.WriteAllTextAsync(outputPath, json + "\n");
        }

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
