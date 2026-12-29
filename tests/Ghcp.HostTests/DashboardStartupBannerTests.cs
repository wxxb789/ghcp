using System.Text;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardStartupBannerTests
{
    [Test]
    public async Task WildcardBindStillPrintsTheLoopbackDashboardUrl(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(apiBaseOverrideSuffix: "/");
        var probe = new BannerWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner-0017a");

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new()
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_EDITOR_VERSION_URL"] = "off",
                    ["NO_COLOR"] = "1",
                });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<int> run = StartCommand.RunAsync(
                new StartCommandOptions("0.0.0.0", null, MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                    BindEphemeralPort = probe.Bind,
                },
                environment,
                new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero)),
                probe,
                error,
                cancellation.Token);

            await Task.WhenAny(probe.Ready, run);
            int? port = probe.Port;
            await Assert.That(port.HasValue).IsTrue().Because(probe.Text);
            cancellation.Cancel();
            int exitCode = await run;
            await Assert.That(exitCode).IsEqualTo(0);

            string[] lines = probe.Text.Split('\n').Select(static line => line.TrimEnd('\r')).ToArray();
            string? endpoint = lines.FirstOrDefault(line => line.StartsWith("  Endpoint    ", StringComparison.Ordinal));
            string? dashboard = lines.FirstOrDefault(line => line.StartsWith("  Dashboard   ", StringComparison.Ordinal));
            string? localProxy = lines.FirstOrDefault(line => line.StartsWith("  Local Proxy ", StringComparison.Ordinal));
            await Assert.That(dashboard).IsNotNull().Because(probe.Text);
            await Assert.That(localProxy).IsNotNull().Because(probe.Text);
            await Assert.That(endpoint).IsNotNull().Because(probe.Text);
            await Assert.That(dashboard).IsEqualTo($"  Dashboard   http://127.0.0.1:{port}/dashboard");
            await Assert.That(localProxy).IsEqualTo($"  Local Proxy http://0.0.0.0:{port}");
            await Assert.That(Array.IndexOf(lines, endpoint)).IsLessThan(Array.IndexOf(lines, dashboard));
            await Assert.That(Array.IndexOf(lines, dashboard)).IsLessThan(Array.IndexOf(lines, localProxy));
            await Assert.That(dashboard!.Contains("::", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private sealed class BannerWriter : TextWriter
    {
        private readonly StringBuilder _text = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? _listenUrl;
        private bool _readySeen;

        public override Encoding Encoding => Encoding.UTF8;

        public Task Ready => _ready.Task;

        /// <summary>The port Kestrel bound, reported by the seam before the banner is written.</summary>
        public int? Port => _listenUrl is null ? null : new Uri(_listenUrl).Port;

        public void Bind(string listenUrl) => _listenUrl = listenUrl;

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
            }

            MarkReadyIfComplete();
        }

        public override void Write(string? value)
        {
            if (value is null)
            {
                return;
            }

            lock (_text)
            {
                _text.Append(value);
            }

            MarkReadyIfComplete();
        }

        private void MarkReadyIfComplete()
        {
            if (_readySeen)
            {
                return;
            }

            bool complete;
            lock (_text)
            {
                complete = _text.ToString().Contains("    claude-haiku-*", StringComparison.Ordinal);
            }

            if (complete)
            {
                _readySeen = true;
                _ready.TrySetResult();
            }
        }
    }
}
