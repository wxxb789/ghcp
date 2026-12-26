using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ResponsesChatBridgeConfigTests
{
    private sealed record BridgeChildProduct(
        Process Process,
        int Port,
        StringBuilder Stdout,
        StringBuilder Stderr,
        TaskCompletionSource Ready);

    private static Process StartBridgeChildProduct(string mockUrl, string home, int port)
    {
        string appHost = HostSignals.ProductExecutablePath;
        string executable;
        var arguments = new List<string>();
        if (File.Exists(appHost))
        {
            executable = appHost;
        }
        else
        {
            executable = "dotnet";
            arguments.Add(Path.Combine(AppContext.BaseDirectory, "ghcp.dll"));
        }

        arguments.AddRange(
        [
            "start",
            "--port",
            port.ToString(),
            "--github-token",
            MockCredentials.GitHubToken,
            "--github-api-base-url",
            mockUrl,
            "--github-base-url",
            mockUrl,
        ]);

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = HostFixture.RepoRoot(),
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GHCP_HOME"] = home;
        info.Environment["GHCP_EDITOR_VERSION_URL"] = "off";
        info.Environment["NO_COLOR"] = "1";
        foreach (string name in new[]
                 {
                     "GHCP_USE_ENV_PROXY",
                     "GHCP_GITHUB_TOKEN",
                     "GHCP_EXTRA_CA_CERTS",
                     "HTTP_PROXY",
                     "HTTPS_PROXY",
                     "ALL_PROXY",
                     "NO_PROXY",
                     "http_proxy",
                     "https_proxy",
                     "all_proxy",
                     "no_proxy",
                     "MODEL_FALLBACK_CLAUDE_OPUS",
                     "MODEL_FALLBACK_CLAUDE_SONNET",
                     "MODEL_FALLBACK_CLAUDE_HAIKU",
                 })
        {
            info.Environment.Remove(name);
        }

        return Process.Start(info) ?? throw new InvalidOperationException("failed to start " + executable);
    }

    private static async Task<BridgeChildProduct> StartListeningAsync(string mockUrl, string home, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            int port = HostFixture.FindFreePort();
            Process process = StartBridgeChildProduct(mockUrl, home, port);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (stdout)
                {
                    stdout.AppendLine(e.Data);
                    if (e.Data.Contains("    claude-haiku-*", StringComparison.Ordinal))
                    {
                        ready.TrySetResult();
                    }
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (stderr)
                {
                    stderr.AppendLine(e.Data);
                }
            };
            process.Exited += (_, _) => exited.TrySetResult();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Task completed = await Task.WhenAny(ready.Task, exited.Task).WaitAsync(ct);
            if (completed == ready.Task)
            {
                return new BridgeChildProduct(process, port, stdout, stderr, ready);
            }

            process.WaitForExit();
            string error;
            lock (stderr)
            {
                error = stderr.ToString();
            }

            int exitCode = process.ExitCode;
            process.Dispose();
            if (attempt >= 3 || !error.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"the product exited {exitCode} before its banner: {error}");
            }
        }
    }

    private static async Task<(int Status, string Body, long ChatCalls)> RunAsync(
        string? configJson,
        string request,
        CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = Path.Combine(Path.GetTempPath(), $"ghcp-bridge-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        Process? process = null;
        try
        {
            if (configJson is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(home, "config.json"), configJson, ct);
            }

            BridgeChildProduct product = await StartListeningAsync(mock.Url, home, ct);
            process = product.Process;
            using var handler = new SocketsHttpHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            using var content = new StringContent(request, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using HttpResponseMessage response = await client.PostAsync(
                $"http://127.0.0.1:{product.Port}/responses", content, ct);
            string body = await response.Content.ReadAsStringAsync(ct);
            return ((int)response.StatusCode, body, mock.Control.GetPathCount(MockEndpointMap.ChatPath));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            process?.Dispose();
            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Test, Timeout(10_000), NotInParallel]
    public async Task ConfigFileFlagTrueServesTheBridge(CancellationToken ct)
    {
        const string request =
            """{"model":"claude-haiku-4.5","store":false,"stream":false,"input":[{"type":"message","role":"user","content":"hello"}]}""";
        (int status, string body, long chatCalls) = await RunAsync(
            """{"responsesChatCompletionsFallback":true}""",
            request,
            ct);
        await Assert.That(status).IsEqualTo(200).Because(body);
        await Assert.That(chatCalls).IsEqualTo(1);
        using JsonDocument document = JsonDocument.Parse(body);
        await Assert.That(document.RootElement.GetProperty("status").GetString()).IsEqualTo("completed");
        await Assert.That(document.RootElement.GetProperty("output_text").GetString()).IsNotEmpty();
    }

    [Test, Timeout(10_000), NotInParallel]
    public async Task ConfigFileFlagAbsentKeepsTheResponses400(CancellationToken ct)
    {
        const string request =
            """{"model":"claude-sonnet-5","store":false,"stream":false,"input":[{"type":"message","role":"user","content":"hello"}]}""";
        (int status, string body, long chatCalls) = await RunAsync(null, request, ct);
        await Assert.That(status).IsEqualTo(400).Because(body);
        await Assert.That(chatCalls).IsEqualTo(0);
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("The selected model does not support the responses endpoint.");
    }
}
