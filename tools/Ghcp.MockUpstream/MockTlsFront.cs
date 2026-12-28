using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ghcp.MockUpstream.Certificates;

namespace Ghcp.MockUpstream;

/// <summary>
/// Benchmark CONNECT TLS front (performance.md rule 2/4): accepts CONNECT host:443, terminates
/// TLS with a throwaway leaf for the requested SNI issued by a harness CA written to
/// <see cref="ca-a.pem"/>, and relays the plaintext HTTP to the mock's loopback listener. The
/// front never dials the CONNECT authority; it only forwards to the mock port.
/// </summary>
public sealed class MockTlsFront : IAsyncDisposable
{
    private const int MaximumHeaderBytes = 16 * 1024;
    private readonly TcpListener _listener;
    private readonly Func<int> _targetPort;
    private readonly X509Certificate2 _authority;
    private readonly ConcurrentDictionary<string, X509Certificate2> _leaves = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _acceptLoop;

    private static readonly string[] KnownHosts =
    [
        "api.github.com",
        "github.com",
        "aur.archlinux.org",
        "api.githubcopilot.com",
        "api.individual.githubcopilot.com",
        "raw.githubusercontent.com",
    ];

    private MockTlsFront(TcpListener listener, Func<int> targetPort, string caDirectory, TimeProvider? timeProvider)
    {
        _listener = listener;
        _targetPort = targetPort;
        _authority = TestCertificateAuthority.CreateRoot();
        Directory.CreateDirectory(caDirectory);
        File.WriteAllText(Path.Combine(caDirectory, "ca-a.pem"), _authority.ExportCertificatePem());
        // Generating an RSA leaf on Windows costs hundreds of milliseconds; pre-issue the hosts the
        // proxies contact at startup so cold-start does not charge proxy code for mock certificate work.
        foreach (string host in KnownHosts)
        {
            _ = LeafFor(host);
        }

        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public static MockTlsFront Start(int port, string caDirectory, Func<int> targetPort, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caDirectory);
        ArgumentNullException.ThrowIfNull(targetPort);
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return new MockTlsFront(listener, targetPort, caDirectory, timeProvider);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Shutting down.
        }

        foreach (X509Certificate2 leaf in _leaves.Values)
        {
            leaf.Dispose();
        }

        _authority.Dispose();
        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                byte[] header = await ReadHeaderAsync(stream, _shutdown.Token);

                if (header.Length == 0)
                {
                    return;
                }

                string text = Encoding.ASCII.GetString(header);
                string[] lines = text.Split("\r\n", StringSplitOptions.None);
                string[] requestLine = lines[0].Split(' ');

                if (requestLine.Length < 2
                    || !requestLine[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase)
                    || !TrySplitAuthority(requestLine[1], out string host, out int port)
                    || port != 443)
                {
                    await WriteAsync(stream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                    return;
                }

                await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n");
                using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
                await ssl.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions
                    {
                        ServerCertificateSelectionCallback = (_, name) =>
                            LeafFor(string.IsNullOrEmpty(name) ? host : name),
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        ApplicationProtocols = [SslApplicationProtocol.Http11],
                        ClientCertificateRequired = false,
                    },
                    _shutdown.Token);

                using var upstream = new TcpClient();
                await upstream.ConnectAsync(IPAddress.Loopback, _targetPort(), _shutdown.Token);
                await MockConnectProxy.RelayAsync(ssl, upstream.GetStream(), _shutdown.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                or ObjectDisposedException or AuthenticationException)
            {
                // The client went away, rejected the harness CA or the front is shutting down.
            }
        }
    }

    private X509Certificate2 LeafFor(string host)
    {
        lock (_leaves)
        {
            return _leaves.GetOrAdd(host, static (name, authority) =>
            {
                using X509Certificate2 issued = TestCertificateAuthority.CreateLeafForHost(authority, name);
                return TestCertificateAuthority.LoadTlsLeaf(issued);
            }, _authority);
        }
    }

    private static async Task<byte[]> ReadHeaderAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(1024);
        byte[] single = new byte[1];

        while (bytes.Count < MaximumHeaderBytes)
        {
            int read = await stream.ReadAsync(single, cancellationToken);

            if (read == 0)
            {
                break;
            }

            bytes.Add(single[0]);

            if (bytes.Count >= 4
                && bytes[^4] == (byte)'\r'
                && bytes[^3] == (byte)'\n'
                && bytes[^2] == (byte)'\r'
                && bytes[^1] == (byte)'\n')
            {
                break;
            }
        }

        return [.. bytes];
    }

    private static Task WriteAsync(NetworkStream stream, string text) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

    private static bool TrySplitAuthority(string authority, out string host, out int port)
    {
        host = authority;
        port = 0;

        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');

            if (close < 0)
            {
                return false;
            }

            host = authority[1..close];
            return close + 2 < authority.Length && int.TryParse(authority[(close + 2)..], out port);
        }

        int colon = authority.LastIndexOf(':');

        if (colon <= 0)
        {
            return false;
        }

        host = authority[..colon];
        return int.TryParse(authority[(colon + 1)..], out port);
    }
}
