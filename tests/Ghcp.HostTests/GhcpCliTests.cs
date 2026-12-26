using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Hosting;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;
using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class GhcpCliTests
{
    [Test, Timeout(10_000)]
    public async Task TheCliTerminationBudgetExceedsTheDrainCap(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(GhcpCli.ProcessTerminationTimeout).IsGreaterThan(GhcpApplication.DefaultShutdownTimeout);
    }

    [Test, Timeout(10_000)]
    [NotInParallel]
    public async Task ParserTerminationCannotCutTheThirtySecondDrain(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(holdStream: true);
        string home = Path.Combine(Path.GetTempPath(), $"ghcp-cli-termination-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        bool allocatedConsole = false;
        Process? process = null;

        try
        {
            allocatedConsole = HostSignals.PrepareConsole();

            RunningProduct product = await StartListeningProductAsync(mock.Url, home, ct);
            process = product.Process;
            // Only after the child inherited the console: setting this first would make the child ignore it.
            HostSignals.IgnoreCtrlCInTestProcess();

            using var handler = new SocketsHttpHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            byte[] body = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s2", "request.json"), ct);
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using HttpResponseMessage response = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{product.Port}/chat/completions")
                {
                    Content = content,
                },
                HttpCompletionOption.ResponseHeadersRead,
                ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
            Task<string> responseBody = response.Content.ReadAsStringAsync(ct);

            bool sent = HostSignals.SendShutdownSignal(process);
            await Assert.That(sent).IsTrue();
            await product.ShutdownLine.Task.WaitAsync(ct);

            // A separate process has no injectable clock: hold the stream past System.CommandLine's
            // 2 s default termination timeout so only the configured 35 s budget lets it finish.
            await Task.Delay(TimeSpan.FromSeconds(3), TimeProvider.System, ct);

            mock.Gate.Release();

            string finished = await responseBody.WaitAsync(ct);
            await process.WaitForExitAsync(ct);
            process.WaitForExit();

            await Assert.That(finished.EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
            await Assert.That(process.ExitCode).IsEqualTo(0);
            string finalStdout;
            lock (product.Stdout)
            {
                finalStdout = product.Stdout.ToString();
            }

            string finalStderr;
            lock (product.Stderr)
            {
                finalStderr = product.Stderr.ToString();
            }

            await Assert.That(finalStdout).Contains("Shutting down gracefully...");
            await Assert.That(finalStderr.ReplaceLineEndings("\n")).IsEqualTo(
                "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active.\n");
        }
        finally
        {
            if (process is not null)
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                    }
                }

                process.Dispose();
            }

            if (allocatedConsole)
            {
                HostSignals.ReleaseConsole(allocated: true);
            }

            if (Directory.Exists(home))
            {
                Directory.Delete(home, recursive: true);
            }
        }
    }

    [Test, Timeout(10_000)]
    [Arguments("start --bogus")]
    [Arguments("nosuchcmd")]
    [Arguments("start --port")]
    [Arguments("auth --account -x")]
    public async Task ParseErrorsExitTwoAndKeepTheMessageOnStderr(string arguments, CancellationToken ct)
    {
        (int exitCode, _, string error) = await InvokeAsync(ct, arguments.Split(' '));

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).IsNotEmpty();
    }

    [Test, Timeout(10_000)]
    [Arguments("+80")]
    [Arguments("80.0")]
    [Arguments("0x50")]
    [Arguments("0")]
    [Arguments("65536")]
    [Arguments("")]
    public async Task InvalidPortValuesExitTwoNamingTheRawValue(string raw, CancellationToken ct)
    {
        (int exitCode, _, string error) = await InvokeAsync(ct, "start", "--port", raw);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).Contains("Invalid --port value \"" + raw + "\"");
    }

    [Test, Timeout(10_000)]
    [Arguments(" 8080 ")]
    [Arguments("1")]
    public async Task AcceptedPortValuesReachTheHandler(string raw, CancellationToken ct)
    {
        (int exitCode, _, string error) = await InvokeAsync(ct, "start", "--port", raw);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("accountRouting selects missing default account \"x\".");
    }

    [Test, Timeout(10_000)]
    public async Task ShortPortAliasIsAccepted(CancellationToken ct)
    {
        (int exitCode, _, string error) = await InvokeAsync(ct, "start", "-p", "1");

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("accountRouting selects missing default account \"x\".");
    }

    private static async Task<(int ExitCode, string Output, string Error)> InvokeAsync(CancellationToken ct, params string[] args)
    {
        string home = Path.Combine(Path.GetTempPath(), $"ghcp-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(home, "config.json"),
                """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"x"}}""", ct);

            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await GhcpCli.InvokeAsync(args, output, error, environment, OutboundGuard.Configure).WaitAsync(ct);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// A separate process cannot bind port 0 (`--port 0` is exit 2 by contract), so the port handed to it can
    /// still be taken between the probe and the bind. The child prints its banner only after the bind
    /// succeeds, so an address-in-use exit before the banner is retried with a fresh port, at most three times.
    /// </summary>
    private static async Task<RunningProduct> StartListeningProductAsync(
        string mockUrl,
        string home,
        CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            int port = HostFixture.FindFreePort();
            Process process = StartProduct(mockUrl, home, port);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var bannerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var shutdownLine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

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
                        bannerReady.TrySetResult();
                    }

                    if (e.Data.Contains("Shutting down gracefully...", StringComparison.Ordinal))
                    {
                        shutdownLine.TrySetResult();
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
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                Task first = await Task.WhenAny(bannerReady.Task, process.WaitForExitAsync(ct))
                    .WaitAsync(ct);
                if (ReferenceEquals(first, bannerReady.Task))
                {
                    return new RunningProduct(process, port, stdout, stderr, shutdownLine);
                }
            }
            catch
            {
                Kill(process);
                process.Dispose();
                throw;
            }

            process.WaitForExit();
            string childError;
            lock (stderr)
            {
                childError = stderr.ToString();
            }

            int exitCode = process.ExitCode;
            process.Dispose();
            if (attempt >= 3 || !childError.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"the product exited {exitCode} before its banner: {childError}");
            }
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private sealed record RunningProduct(
        Process Process,
        int Port,
        StringBuilder Stdout,
        StringBuilder Stderr,
        TaskCompletionSource ShutdownLine);

    private static Process StartProduct(string mockUrl, string home, int port)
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

}
