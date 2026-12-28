using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorConfigTests
{
    private sealed record ChildProduct(Process Process, int Port, StringBuilder Stdout, StringBuilder Stderr);

    private static Process StartChild(string mockUrl, string home, int port)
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

    private static async Task<ChildProduct> StartChildListeningAsync(string mockUrl, string home, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            int port = HostFixture.FindFreePort();
            Process process = StartChild(mockUrl, home, port);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    return;
                }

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
                if (e.Data is null)
                {
                    return;
                }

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
                return new ChildProduct(process, port, stdout, stderr);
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

    private static async Task<(int Status, string Body, string? Media)> SendAsync(
        int port,
        HttpMethod method,
        string path,
        string? body,
        CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await client.SendAsync(request, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct), response.Content.Headers.ContentType?.MediaType);
    }

    private static async Task WithChildAsync(
        string? configJson,
        string? captureDirectory,
        Func<int, HostMockServer, Task> run,
        CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(captureDirectory: captureDirectory);
        string home = Path.Combine(Path.GetTempPath(), $"ghcp-emulator-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        Process? process = null;
        try
        {
            if (configJson is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(home, "config.json"), configJson, ct);
            }

            ChildProduct product = await StartChildListeningAsync(mock.Url, home, ct);
            process = product.Process;
            await run(product.Port, mock);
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
    public async Task ConfigFileEnablesEmulatorAndTtl(CancellationToken ct)
    {
        string captureDirectory = HostFixture.NewTempDirectory("ghcp-emulator-config-capture");
        try
        {
            await WithChildAsync(
                """{"responsesOfficialEmulator":true,"responsesOfficialEmulatorTtlSeconds":600}""",
                captureDirectory,
                async (port, mock) =>
                {
                    (int status, string body, _) = await SendAsync(
                        port,
                        HttpMethod.Post,
                        "/responses",
                        """{"model":"gpt-4.1","input":"hello"}""",
                        ct);
                    await Assert.That(status).IsEqualTo(200).Because(body);
                    JsonNode created = JsonNode.Parse(body)!;
                    await Assert.That(created["store"]!.GetValue<bool>()).IsTrue();
                    await Assert.That(created["conversation"]?["id"]).IsNotNull();
                    string id = created["id"]!.GetValue<string>();

                    (int retrieveStatus, string retrieveBody, _) = await SendAsync(
                        port,
                        HttpMethod.Get,
                        "/v1/responses/" + id,
                        null,
                        ct);
                    await Assert.That(retrieveStatus).IsEqualTo(200).Because(retrieveBody);
                    await Assert.That(ResponsesParitySupport.CanonicalEqual(retrieveBody, body)).IsTrue().Because(retrieveBody);
                    await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(1);
                    List<ResponsesParitySupport.ResponsesCaptureEntry> captures =
                        ResponsesParitySupport.ReadCapture(captureDirectory);
                    await Assert.That(captures.Count(entry => entry.Path == MockEndpointMap.ResponsesPath)).IsEqualTo(1);
                    await Assert.That(captures.Any(entry => entry.Path.StartsWith("/responses/", StringComparison.Ordinal))).IsFalse();
                },
                ct);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(captureDirectory);
        }
    }

    [Test, Timeout(10_000), NotInParallel]
    public async Task DefaultConfigKeepsStatelessPassthrough(CancellationToken ct)
    {
        string captureDirectory = HostFixture.NewTempDirectory("ghcp-emulator-default-capture");
        try
        {
            await WithChildAsync(
                null,
                captureDirectory,
                async (port, mock) =>
                {
                    (int status, string body, _) = await SendAsync(
                        port,
                        HttpMethod.Post,
                        "/responses",
                        """{"model":"gpt-4.1","input":"hello"}""",
                        ct);
                    await Assert.That(status).IsEqualTo(200).Because(body);
                    JsonNode response = JsonNode.Parse(body)!;
                    await Assert.That(response.AsObject().ContainsKey("conversation")).IsFalse();
                    await Assert.That(response.AsObject().ContainsKey("store")).IsFalse();
                    await Assert.That(ResponsesParitySupport.CanonicalEqual(
                        body,
                        """{"id":"resp_mock","object":"response","status":"completed","output":[]}""")).IsTrue().Because(body);

                    List<ResponsesParitySupport.ResponsesCaptureEntry> captures =
                        ResponsesParitySupport.ReadCapture(captureDirectory);
                    ResponsesParitySupport.ResponsesCaptureEntry create =
                        captures.Single(entry => entry.Path == MockEndpointMap.ResponsesPath);
                    using JsonDocument document = JsonDocument.Parse(create.Body);
                    await Assert.That(document.RootElement.GetProperty("store").GetBoolean()).IsFalse();

                    (int retrieveStatus, string retrieveBody, _) = await SendAsync(
                        port,
                        HttpMethod.Get,
                        "/v1/responses/resp_mock",
                        null,
                        ct);
                    await Assert.That(retrieveStatus).IsEqualTo(200).Because(retrieveBody);
                    await Assert.That(mock.Control.GetPathCount("/responses/resp_mock")).IsEqualTo(1);
                },
                ct);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(captureDirectory);
        }
    }
}
